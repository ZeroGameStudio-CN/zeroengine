using System;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Display;

namespace ZeroEngine.PlayerSettings.Tests
{
    public sealed class DisplayPreviewTests
    {
        [Test]
        public void Timeout_RestoresCapturedDisplayState()
        {
            var original = new DisplayState(FullScreenMode.Windowed, 1280, 720, 60, 0, 120, "Low");
            var driver = new FakeDriver(original);
            var confirmation = new DisplayPreviewConfirmation(
                new DisplaySettingsApplier(driver), TimeSpan.FromSeconds(15));
            var now = DateTimeOffset.UtcNow;

            confirmation.Begin(now);
            driver.State = new DisplayState(FullScreenMode.FullScreenWindow, 1920, 1080, 0, 1, -1, "High");

            Assert.That(confirmation.Update(now.AddSeconds(14)), Is.False);
            Assert.That(confirmation.Update(now.AddSeconds(15)), Is.True);
            Assert.That(driver.State.Width, Is.EqualTo(1280));
            Assert.That(driver.State.QualityName, Is.EqualTo("Low"));
        }

        [Test]
        public void MonotonicDeadline_IgnoresBackwardWallClockJump_AndReChecksOnFocusRegain()
        {
            var original = new DisplayState(FullScreenMode.Windowed, 1280, 720, 60, 0, 120, "Low");
            var driver = new FakeDriver(original);
            double mono = 100d;
            var confirmation = new DisplayPreviewConfirmation(
                new DisplaySettingsApplier(driver), TimeSpan.FromSeconds(15), monotonicClock: () => mono);
            var startWall = DateTimeOffset.UtcNow;

            confirmation.Begin(startWall);
            driver.State = new DisplayState(FullScreenMode.FullScreenWindow, 1920, 1080, 0, 1, -1, "High");

            // Wall clock jumps backward 1 hour, monotonic clock advances 16s -> must still expire!
            mono += 16d;
            Assert.That(confirmation.Update(startWall.AddHours(-1)), Is.True);
            Assert.That(driver.State.Width, Is.EqualTo(1280));

            // Focus regain immediately re-checks monotonic expiration
            confirmation.Begin(startWall);
            driver.State = new DisplayState(FullScreenMode.FullScreenWindow, 2560, 1440, 0, 1, -1, "High");
            mono += 15.5d;
            Assert.That(confirmation.OnApplicationFocus(false), Is.False);
            Assert.That(confirmation.IsPending, Is.True);
            Assert.That(confirmation.OnApplicationFocus(true), Is.True);
            Assert.That(confirmation.IsPending, Is.False);
            Assert.That(driver.State.Width, Is.EqualTo(1280));
        }

        [Test]
        public void RestoreFailure_IsPropagated_AndContinuousBeginPreservesOriginalBaseline()
        {
            var original = new DisplayState(FullScreenMode.Windowed, 1280, 720, 60, 0, 120, "Low");
            var driver = new FakeDriver(original);
            double mono = 0d;
            var confirmation = new DisplayPreviewConfirmation(
                new DisplaySettingsApplier(driver), TimeSpan.FromSeconds(15), monotonicClock: () => mono);

            confirmation.Begin();
            driver.State = new DisplayState(FullScreenMode.Windowed, 1600, 900, 60, 0, 120, "Low");
            // Second Begin while pending must keep original 1280x720 baseline!
            mono += 5d;
            confirmation.Begin();
            driver.State = new DisplayState(FullScreenMode.FullScreenWindow, 1920, 1080, 60, 0, 120, "High");

            driver.FailApply = true;
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, "[DisplayPreviewConfirmation] Failed to restore previous display state: fake-restore-failed");
            SettingApplyResult cancelRes = confirmation.CancelWithResult();
            Assert.That(cancelRes.Success, Is.False);
            Assert.That(cancelRes.Error, Is.EqualTo("fake-restore-failed"));
            Assert.That(confirmation.LastRestoreResult.Success, Is.False);
            Assert.That(confirmation.IsPending, Is.False);

            // Successful rollback restores original 1280x720
            driver.FailApply = false;
            driver.State = original;
            confirmation.Begin();
            driver.State = new DisplayState(FullScreenMode.FullScreenWindow, 1920, 1080, 60, 0, 120, "High");
            confirmation.Begin();
            driver.State = new DisplayState(FullScreenMode.Windowed, 1600, 900, 60, 0, 120, "Medium");
            Assert.That(confirmation.CancelWithResult().Success, Is.True);
            Assert.That(driver.State.Width, Is.EqualTo(1280));
            Assert.That(driver.State.QualityName, Is.EqualTo("Low"));
        }

        [Test]
        public void DisplaySettingsApplier_BackedByDisplayService_HasZeroSetResolutionForVSyncOrQualityOnly()
        {
            var backend = new FakeDisplayBackend();
            var displayService = new DisplayService(DisplayPolicy.CreateDesktop16By9With16By10(), backend);
            var applier = new DisplaySettingsApplier(displayService);

            var initial = new DisplayState(FullScreenMode.FullScreenWindow, 1920, 1080, 60, 1, 144, "High", confineCursor: false);
            Assert.That(applier.Restore(initial).Success, Is.True);
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));

            // Change VSync + FPS + Quality + ConfineCursor -> 0 extra SetResolution calls!
            var noModeChange = new DisplayState(FullScreenMode.FullScreenWindow, 1920, 1080, 60, 0, 120, "Low", confineCursor: true);
            Assert.That(applier.Restore(noModeChange).Success, Is.True);
            Assert.That(backend.SetResolutionCalls, Is.EqualTo(1));
            Assert.That(backend.VSyncCount, Is.EqualTo(0));
            Assert.That(backend.TargetFrameRate, Is.EqualTo(120));
            Assert.That(backend.QualityLevel, Is.EqualTo(0));
            Assert.That(backend.CursorLockState, Is.EqualTo(CursorLockMode.Confined));
        }

        private sealed class FakeDriver : IDisplaySettingsDriver
        {
            public FakeDriver(DisplayState state) => State = state;
            public DisplayState State { get; set; }
            public bool FailApply { get; set; }
            public DisplayState Capture() => State;

            public SettingApplyResult Apply(DisplayState state)
            {
                if (FailApply)
                    return SettingApplyResult.Failed("fake-restore-failed");
                State = state;
                return SettingApplyResult.Applied();
            }
        }

        private sealed class FakeDisplayBackend : IPlatformDisplayBackend
        {
            public DisplayPlatformFamily PlatformFamily => DisplayPlatformFamily.Windows;
            public bool IsEditor => false;
            public bool IsBatchMode => false;
            public bool IsPlaying => true;
            public bool IsFocused => true;
            public bool CanApplyScreenResolution => true;
            public FullScreenMode ScreenFullScreenMode { get; set; } = FullScreenMode.FullScreenWindow;
            public int ScreenWidth { get; set; } = 1920;
            public int ScreenHeight { get; set; } = 1080;
            public Resolution CurrentResolution { get; set; } = new() { width = 1920, height = 1080, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } };
            public Resolution[] SupportedResolutions { get; } = { new() { width = 1920, height = 1080, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } } };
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
