using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Core;

namespace ZeroEngine.Display.Tests
{
    public sealed class DisplayServiceTests
    {
        [Test]
        public void Apply_VSyncFrameRateAndQualityOnlyChanges_NeverCallSetResolution()
        {
            var backend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows);
            var service = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), backend);

            DisplayApplyResult initial = service.Apply(new DisplayRequest(
                FullScreenMode.FullScreenWindow, 1920, 1080, vSyncCount: 1, frameRateLimit: 120, qualityName: "High"));
            Assert.That(initial.Success, Is.True);
            Assert.That(initial.ResolutionSetCount, Is.EqualTo(1));
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(-1));
            Assert.That(service.Effective.PreferredFrameRateLimit, Is.EqualTo(120));

            // Turn off VSync and cap at 144 -> 0 SetResolution calls!
            DisplayApplyResult fpsChange = service.ApplyFrameRateAndVSync(0, 144);
            Assert.That(fpsChange.Success, Is.True);
            Assert.That(fpsChange.ResolutionSetCount, Is.EqualTo(0));
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));
            Assert.That(backend.VSyncCount, Is.EqualTo(0));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(144));

            // Same quality -> 0 SetQualityLevel calls, 0 SetResolution calls
            DisplayApplyResult sameQuality = service.ApplyQuality("High");
            Assert.That(sameQuality.QualityChanged, Is.False);
            Assert.That(backend.SetQualityCalls, Is.EqualTo(0));
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));

            // Different quality -> 1 SetQualityLevel call, 0 SetResolution calls, frame cap preserved
            DisplayApplyResult lowQuality = service.ApplyQuality("Low");
            Assert.That(lowQuality.QualityChanged, Is.True);
            Assert.That(backend.SetQualityCalls, Is.EqualTo(1));
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(144));
            Assert.That(backend.VSyncCount, Is.EqualTo(0));
        }

        [Test]
        public void WindowedWorkAreaClamp_PreservesPreferredResolutionWhenReturningToFullScreen()
        {
            var backend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows)
            {
                WorkAreaBounds = new WindowedWorkAreaBounds(
                    new RectInt(0, 0, 1920, 1040),
                    new Vector2Int(1904, 992),
                    new Vector2Int(16, 48),
                    dpi: 96u,
                    isTrusted: true)
            };
            var service = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), backend);

            DisplayApplyResult windowed = service.Apply(new DisplayRequest(FullScreenMode.Windowed, 1920, 1080));
            Assert.That(windowed.EffectiveState.PreferredWidth, Is.EqualTo(1920));
            Assert.That(windowed.EffectiveState.PreferredHeight, Is.EqualTo(1080));
            Assert.That(windowed.EffectiveState.EffectiveWidth, Is.EqualTo(1600));
            Assert.That(windowed.EffectiveState.EffectiveHeight, Is.EqualTo(900));

            DisplayApplyResult fullscreen = service.Apply(service.Requested.WithFullScreenMode(FullScreenMode.FullScreenWindow));
            Assert.That(fullscreen.EffectiveState.EffectiveWidth, Is.EqualTo(1920));
            Assert.That(fullscreen.EffectiveState.EffectiveHeight, Is.EqualTo(1080));
        }

        [Test]
        public void PollExternalWindowChanges_SuppressesFalseAltEnterDuringPendingTransition_AndEmitsAfterSettle()
        {
            var backend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows)
            {
                AutoApplyResolutionToObserved = false,
                ScreenFullScreenMode = FullScreenMode.Windowed,
                ScreenWidth = 1280,
                ScreenHeight = 720
            };
            var service = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), backend);
            var events = new List<DisplayStateChangedEvent>();
            service.StateChanged += e => events.Add(e);

            service.Apply(new DisplayRequest(FullScreenMode.FullScreenWindow, 1920, 1080));
            Assert.That(service.HasPendingTransition, Is.True);

            // Transition frame still reports old Windowed mode -> must NOT fire ExternalWindowChange
            Assert.That(service.PollExternalWindowChanges(), Is.False);
            Assert.That(service.Effective.FullScreenMode, Is.EqualTo(FullScreenMode.FullScreenWindow));

            // Transition settles
            backend.ScreenFullScreenMode = FullScreenMode.FullScreenWindow;
            backend.ScreenWidth = 1920;
            backend.ScreenHeight = 1080;
            Assert.That(service.PollExternalWindowChanges(), Is.False);
            Assert.That(service.HasPendingTransition, Is.False);

            // Real external Alt+Enter to Windowed -> detected, 0 SetResolution calls!
            int setsBefore = backend.SetResolutionCalls;
            backend.ScreenFullScreenMode = FullScreenMode.Windowed;
            backend.ScreenWidth = 1600;
            backend.ScreenHeight = 900;
            Assert.That(service.PollExternalWindowChanges(), Is.True);
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(setsBefore));
            Assert.That(service.Effective.FullScreenMode, Is.EqualTo(FullScreenMode.Windowed));
            Assert.That(events[events.Count - 1].Source, Is.EqualTo(DisplayTransitionSource.ExternalWindowChange));
            Assert.That(events[events.Count - 1].WasExternalChange, Is.True);
        }

        [Test]
        public void WallpaperRestoreContracts_WindowsObserveOnlyCallsZeroSetResolution_MacReappliesOnce()
        {
            var winBackend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows);
            var winService = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), winBackend);
            winService.Apply(new DisplayRequest(FullScreenMode.Windowed, 1280, 720));
            int winCallsBefore = winBackend.SetResolutionCalls;

            winService.NotifyNativeWindowRestored(observeOnly: true);
            Assert.That(winBackend.SetResolutionCalls, Is.EqualTo(winCallsBefore));

            var macBackend = new FakePlatformDisplayBackend(DisplayPlatformFamily.MacOS);
            var macService = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), macBackend);
            macService.Apply(new DisplayRequest(FullScreenMode.FullScreenWindow, 1920, 1080));
            int macCallsBefore = macBackend.SetResolutionCalls;

            DisplayApplyResult macResult = macService.ReapplyDisplayAfterWallpaper();
            Assert.That(macResult.Success, Is.True);
            Assert.That(macBackend.SetResolutionCalls, Is.EqualTo(macCallsBefore + 1));
        }

        [Test]
        public void TryStartupWindowRepair_RepairsOnceAndRespectsExclusiveTransitionLease()
        {
            var backend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows)
            {
                ScreenFullScreenMode = FullScreenMode.Windowed,
                ScreenWidth = 1600,
                ScreenHeight = 900,
                HasNativeMetrics = true,
                NativeWindowRect = new RectInt(-1950, -30, 1616, 948),
                NativeClientRect = new RectInt(0, 0, 1600, 840),
                NativeWorkArea = new RectInt(-1920, 0, 1920, 1040)
            };
            var service = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), backend);

            // Blocked while wallpaper exclusive transition is active
            using (service.BeginExclusiveTransition("Wallpaper", suspendCursorConfinement: true))
            {
                DisplayApplyResult blocked = service.TryStartupWindowRepair();
                Assert.That(blocked.WasNoOp, Is.True);
                Assert.That(backend.SetResolutionCalls, Is.EqualTo(0));
            }

            // Now runs once and clamps window position onto left negative-origin monitor
            DisplayApplyResult repaired = service.TryStartupWindowRepair();
            Assert.That(repaired.Success, Is.True);
            Assert.That(repaired.ResolutionSetCount, Is.EqualTo(1));
            Assert.That(backend.MoveWindowCalls, Is.EqualTo(1));
            Assert.That(backend.LastMovedPosition, Is.EqualTo(new Vector2Int(-1920, 0)));

            // Second attempt is a bounded no-op
            DisplayApplyResult second = service.TryStartupWindowRepair();
            Assert.That(second.WasNoOp, Is.True);
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));
        }

        [Test]
        public void CursorConfinement_DefaultOff_FocusBlurWallpaperSafe_AndNeverHijacksLocked()
        {
            var backend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows) { IsFocused = true };
            var service = new DisplayService(DisplayPolicy.CreateDefault(), backend);

            Assert.That(service.Effective.ConfineCursor, Is.False);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.None));

            service.SetCursorConfinement(true);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));

            service.NotifyApplicationFocus(false);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.None));

            service.NotifyApplicationFocus(true);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));

            using (service.BeginExclusiveTransition("Wallpaper", suspendCursorConfinement: true))
            {
                Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.None));
            }
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));

            // Gameplay locks cursor -> confinement must not overwrite CursorLockMode.Locked
            backend.CursorLockState = CursorLockMode.Locked;
            service.NotifyApplicationFocus(false);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Locked));
            service.NotifyApplicationFocus(true);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Locked));

            // Back to None -> restores Confined, then releases on Quit
            backend.CursorLockState = CursorLockMode.None;
            service.NotifyApplicationFocus(true);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));

            service.NotifyApplicationQuit();
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.None));
        }

        [Test]
        public void DomainReloadReset_DoesNotClearOtherServicesInServiceRegistry()
        {
            var marker = new DummyUnrelatedService();
            using (ServiceRegistry.OverrideForTests(marker))
            {
                DisplayRuntimeHost.ResetStaticStateForDomainReloadDisabled();
                MobileScreenInsetsProvider.InvalidateCache();
                Assert.That(ServiceRegistry.ResolveOrNull<DummyUnrelatedService>(), Is.SameAs(marker));
            }
        }

        [Test]
        public void DisplayRuntimeHost_SceneAttachedClaimsInstance_AndOrphanSelfDestructsWithoutForwardingEvents()
        {
            var awake = typeof(DisplayRuntimeHost).GetMethod("Awake", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var update = typeof(DisplayRuntimeHost).GetMethod("Update", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var onFocus = typeof(DisplayRuntimeHost).GetMethod("OnApplicationFocus", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var onQuit = typeof(DisplayRuntimeHost).GetMethod("OnApplicationQuit", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(awake, Is.Not.Null);
            Assert.That(update, Is.Not.Null);
            Assert.That(onFocus, Is.Not.Null);
            Assert.That(onQuit, Is.Not.Null);

            DisplayRuntimeHost.ResetStaticStateForDomainReloadDisabled();
            var backend = new FakePlatformDisplayBackend(DisplayPlatformFamily.Windows) { IsFocused = true };
            var service = new DisplayService(DisplayPolicy.CreateDefault(), backend);
            service.SetCursorConfinement(true);
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));

            var sharedGo = new GameObject("SharedSceneDisplayHost");
            try
            {
                using (ServiceRegistry.OverrideForTests<IDisplayService>(service))
                {
                    var host = sharedGo.AddComponent<DisplayRuntimeHost>();
                    awake.Invoke(host, null);
                    Assert.That(DisplayRuntimeHost.Instance, Is.SameAs(host));

                    // Scene-attached host survives Update() and keeps shared GameObject intact.
                    update.Invoke(host, null);
                    Assert.That(host != null, Is.True);
                    Assert.That(sharedGo != null, Is.True);

                    // Simulate Domain Reload clearing static _instance without re-running Awake on an orphan instance.
                    var instanceField = typeof(DisplayRuntimeHost).GetField("_instance", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
                    instanceField.SetValue(null, null);

                    // Orphan must NOT forward Focus/Quit events before self-destructing.
                    onFocus.Invoke(host, new object[] { false });
                    Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));
                    onQuit.Invoke(host, null);
                    Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));

                    // Orphan Update destroys only the unowned component, preserving the shared GameObject.
                    update.Invoke(host, null);
                    Assert.That(host == null, Is.True);
                    Assert.That(sharedGo != null, Is.True);
                }
            }
            finally
            {
                DisplayRuntimeHost.ResetStaticStateForDomainReloadDisabled();
                if (sharedGo != null) UnityEngine.Object.DestroyImmediate(sharedGo);
            }
        }

        private sealed class DummyUnrelatedService { }

        private sealed class FakePlatformDisplayBackend : IPlatformDisplayBackend
        {
            public FakePlatformDisplayBackend(DisplayPlatformFamily platform)
            {
                PlatformFamily = platform;
                CanApplyScreenResolution = platform == DisplayPlatformFamily.Windows
                                           || platform == DisplayPlatformFamily.MacOS
                                           || platform == DisplayPlatformFamily.Linux;
                SupportedResolutions = new[]
                {
                    new Resolution { width = 1920, height = 1080, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } },
                    new Resolution { width = 1600, height = 900, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } },
                    new Resolution { width = 1280, height = 720, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } }
                };
                CurrentResolution = SupportedResolutions[0];
                ScreenWidth = 1920;
                ScreenHeight = 1080;
                ScreenFullScreenMode = FullScreenMode.FullScreenWindow;
                QualityNames = new[] { "Low", "Medium", "High" };
                QualityLevel = 2;
            }

            public DisplayPlatformFamily PlatformFamily { get; }
            public bool IsEditor { get; set; }
            public bool IsBatchMode { get; set; }
            public bool IsPlaying { get; set; } = true;
            public bool IsFocused { get; set; } = true;
            public bool CanApplyScreenResolution { get; set; }
            public bool AutoApplyResolutionToObserved { get; set; } = true;
            public FullScreenMode ScreenFullScreenMode { get; set; }
            public int ScreenWidth { get; set; }
            public int ScreenHeight { get; set; }
            public Resolution CurrentResolution { get; set; }
            public Resolution[] SupportedResolutions { get; set; }
            public int VSyncCount { get; set; } = 1;
            public int TargetFrameRate { get; set; } = -1;
            public string[] QualityNames { get; set; }
            public int QualityLevel { get; set; }
            public CursorLockMode CursorLockState { get; set; } = CursorLockMode.None;
            public double MonotonicSeconds { get; set; } = 10d;
            public WindowedWorkAreaBounds WorkAreaBounds { get; set; }
            public bool HasNativeMetrics { get; set; }
            public RectInt NativeWindowRect { get; set; }
            public RectInt NativeClientRect { get; set; }
            public RectInt NativeWorkArea { get; set; }

            public int SetResolutionCalls { get; private set; }
            public int SetQualityCalls { get; private set; }
            public int MoveWindowCalls { get; private set; }
            public Vector2Int LastMovedPosition { get; private set; }

            public void SetQualityLevel(int index, bool applyExpensiveChanges)
            {
                SetQualityCalls++;
                QualityLevel = index;
            }

            public void SetResolution(int width, int height, FullScreenMode mode, RefreshRate refreshRate)
            {
                SetResolutionCalls++;
                if (AutoApplyResolutionToObserved)
                {
                    ScreenWidth = width;
                    ScreenHeight = height;
                    ScreenFullScreenMode = mode;
                    CurrentResolution = new Resolution { width = width, height = height, refreshRateRatio = refreshRate };
                }
            }

            public bool TryGetWindowedWorkArea(out WindowedWorkAreaBounds bounds)
            {
                bounds = WorkAreaBounds;
                return bounds.IsTrusted;
            }

            public bool TryInspectNativeWindow(out DisplayObservedMetrics metrics)
            {
                if (!HasNativeMetrics)
                {
                    metrics = default;
                    return false;
                }

                metrics = new DisplayObservedMetrics(
                    ScreenFullScreenMode,
                    ScreenWidth,
                    ScreenHeight,
                    CurrentResolution.refreshRateRatio,
                    hasNativeWindowMetrics: true,
                    windowRect: NativeWindowRect,
                    clientRect: NativeClientRect,
                    clientOrigin: new Vector2Int(NativeWindowRect.xMin + 8, NativeWindowRect.yMin + 31),
                    workArea: NativeWorkArea,
                    dpi: 96u,
                    style: 0x14CA0000,
                    exStyle: 0x00000100);
                return true;
            }

            public bool TryMoveWindowToPosition(Vector2Int position)
            {
                MoveWindowCalls++;
                LastMovedPosition = position;
                return true;
            }

            public bool TryNudgeClientSize(int clientWidth, int clientHeight) => true;
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        [Test]
        public void Win32WindowInterop_EnumWindowsThunk_IsStaticWithMonoPInvokeCallbackForIl2Cpp()
        {
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            var thunk = typeof(Win32WindowInterop).GetMethod("EnumWindowsThunk", flags);
            Assert.IsNotNull(thunk, "EnumWindows must route through a static thunk method.");
            Assert.IsTrue(thunk.IsStatic);
            Assert.IsTrue(
                System.Attribute.IsDefined(thunk, typeof(AOT.MonoPInvokeCallbackAttribute)),
                "EnumWindowsThunk must carry [AOT.MonoPInvokeCallback] for IL2CPP marshaling.");

            int seen = 0;
            bool enumerated = Win32WindowInterop.EnumWindows((_, _) =>
            {
                seen++;
                return false;
            }, IntPtr.Zero);
            Assert.IsTrue(enumerated || seen > 0, "IL2CPP-safe EnumWindows wrapper should invoke managed callback.");
        }
#endif
    }
}
