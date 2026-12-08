using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Display.Tests
{
    public sealed class DisplayMathTests
    {
        [Test]
        public void RefreshRateEquality_Distinguishes5994From60_AndMatchesEquivalentFractions()
        {
            var ntsc60 = new RefreshRate { numerator = 60000u, denominator = 1001u };
            var exact60 = new RefreshRate { numerator = 60u, denominator = 1u };
            var scaled60 = new RefreshRate { numerator = 120u, denominator = 2u };
            var unspecA = default(RefreshRate);
            var unspecB = new RefreshRate { numerator = 0u, denominator = 1u };

            Assert.That(RefreshRateEquality.AreEqual(ntsc60, exact60), Is.False);
            Assert.That(RefreshRateEquality.AreEqual(exact60, scaled60), Is.True);
            Assert.That(RefreshRateEquality.AreEqual(unspecA, unspecB), Is.True);
            Assert.That(RefreshRateEquality.AreEqual(unspecA, exact60), Is.False);
        }

        [Test]
        public void ShouldCallSetResolution_IsZeroForNonModeChanges_AndExactRatioForExclusiveFullScreen()
        {
            var ntsc60 = new RefreshRate { numerator = 60000u, denominator = 1001u };
            var exact60 = new RefreshRate { numerator = 60u, denominator = 1u };

            Assert.That(DisplayMath.ShouldCallSetResolution(
                true, 1920, 1080, FullScreenMode.Windowed, ntsc60,
                1920, 1080, FullScreenMode.Windowed, exact60), Is.False);

            Assert.That(DisplayMath.ShouldCallSetResolution(
                true, 1920, 1080, FullScreenMode.FullScreenWindow, ntsc60,
                1920, 1080, FullScreenMode.FullScreenWindow, exact60), Is.False);

            Assert.That(DisplayMath.ShouldCallSetResolution(
                true, 1920, 1080, FullScreenMode.ExclusiveFullScreen, ntsc60,
                1920, 1080, FullScreenMode.ExclusiveFullScreen, exact60), Is.True);

            Assert.That(DisplayMath.ShouldCallSetResolution(
                true, 1920, 1080, FullScreenMode.ExclusiveFullScreen, exact60,
                1920, 1080, FullScreenMode.ExclusiveFullScreen, new RefreshRate { numerator = 120u, denominator = 2u }), Is.False);
        }

        [Test]
        public void ResolveWindowedResolution_ClampsToDpiWorkArea_AndSkipsUntrustedWaylandBounds()
        {
            DisplayPolicy policy = DisplayPolicy.CreateDesktop16By9With16By10();
            var modes = new[]
            {
                new Resolution { width = 1920, height = 1080 },
                new Resolution { width = 1600, height = 900 },
                new Resolution { width = 1280, height = 720 }
            };

            // 100% DPI 1080p workArea minus chrome leaves 1904x992 -> steps down to 1600x900
            var trusted100 = new WindowedWorkAreaBounds(
                new RectInt(0, 0, 1920, 1040),
                new Vector2Int(1904, 992),
                new Vector2Int(16, 48),
                dpi: 96u,
                isTrusted: true);
            Resolution clamped100 = DisplayMath.ResolveWindowedResolution(1920, 1080, default, trusted100, modes, policy, true);
            Assert.That(clamped100.width, Is.EqualTo(1600));
            Assert.That(clamped100.height, Is.EqualTo(900));

            // 125% DPI 1080p workArea leaves ~1516x764 -> steps down to 1280x720
            var trusted125 = new WindowedWorkAreaBounds(
                new RectInt(0, 0, 1536, 824),
                new Vector2Int(1516, 764),
                new Vector2Int(20, 60),
                dpi: 120u,
                isTrusted: true);
            Resolution clamped125 = DisplayMath.ResolveWindowedResolution(1920, 1080, default, trusted125, modes, policy, true);
            Assert.That(clamped125.width, Is.EqualTo(1280));
            Assert.That(clamped125.height, Is.EqualTo(720));

            // Untrusted Linux/Wayland workArea must NOT clamp or loop
            var untrusted = new WindowedWorkAreaBounds(default, Vector2Int.zero, Vector2Int.zero, 96u, 1f, isTrusted: false);
            Resolution unclamped = DisplayMath.ResolveWindowedResolution(1920, 1080, default, untrusted, modes, policy, true);
            Assert.That(unclamped.width, Is.EqualTo(1920));
            Assert.That(unclamped.height, Is.EqualTo(1080));
        }

        [Test]
        public void ComputeWorkAreaClampPosition_PreservesNegativeSecondaryMonitorOrigin()
        {
            var leftMonitorWorkArea = new RectInt(-1920, 0, 1920, 1040);
            var shiftedOffTopLeft = new RectInt(-1950, -32, 1280, 760);

            Assert.That(DisplayMath.IsWindowOutsideWorkArea(shiftedOffTopLeft, leftMonitorWorkArea), Is.True);
            Vector2Int clamped = DisplayMath.ComputeWorkAreaClampPosition(shiftedOffTopLeft, leftMonitorWorkArea);
            Assert.That(clamped.x, Is.EqualTo(-1920));
            Assert.That(clamped.y, Is.EqualTo(0));

            var shiftedOffRight = new RectInt(-500, 100, 1280, 760);
            Vector2Int clampedRight = DisplayMath.ComputeWorkAreaClampPosition(shiftedOffRight, leftMonitorWorkArea);
            Assert.That(clampedRight.x, Is.EqualTo(-1280));
            Assert.That(clampedRight.y, Is.EqualTo(100));
        }

        [Test]
        public void NormalizeResolution_FallsBackToClosestReportedModeWhenAspectFilterEmpty_NeverFabricates1280x800()
        {
            DisplayPolicy policy = DisplayPolicy.CreateDesktop16By9With16By10();
            var notchedMacModes = new[]
            {
                new Resolution { width = 3024, height = 1964 },
                new Resolution { width = 1512, height = 982 }
            };

            Resolution resolved = DisplayMath.NormalizeResolution(1512, 982, default, notchedMacModes, policy, allowAlternateAspect: true);
            Assert.That(resolved.width, Is.EqualTo(1512));
            Assert.That(resolved.height, Is.EqualTo(982));
        }

        [Test]
        public void ResolveEffectiveFrameRate_MobileNeverUsesMinusOneForDesktopVSync_AndSnapsDivisors()
        {
            DisplayPolicy policy = DisplayPolicy.CreateDefault();

            Assert.That(DisplayMath.ResolveEffectiveFrameRate(DisplayPlatformFamily.Windows, vSyncCount: 1, preferredFrameRateLimit: 120, 144d, policy), Is.EqualTo(-1));
            Assert.That(DisplayMath.ResolveEffectiveFrameRate(DisplayPlatformFamily.Windows, vSyncCount: 0, preferredFrameRateLimit: 120, 144d, policy), Is.EqualTo(120));

            Assert.That(DisplayMath.ResolveEffectiveFrameRate(DisplayPlatformFamily.IOS, vSyncCount: 1, preferredFrameRateLimit: 60, 120d, policy), Is.EqualTo(60));
            Assert.That(DisplayMath.ResolveEffectiveFrameRate(DisplayPlatformFamily.IOS, vSyncCount: 1, preferredFrameRateLimit: 30, 120d, policy), Is.EqualTo(30));
            Assert.That(DisplayMath.ResolveEffectiveFrameRate(DisplayPlatformFamily.Android, vSyncCount: 1, preferredFrameRateLimit: 90, 60d, policy), Is.EqualTo(60));
            Assert.That(DisplayMath.ResolveEffectiveFrameRate(DisplayPlatformFamily.Android, vSyncCount: 1, preferredFrameRateLimit: -1, 60d, policy), Is.EqualTo(60));
        }

        [Test]
        public void DefaultHandheldDetector_UsesExplicitEnvironmentSignalsOnly()
        {
            var deckDetector = new DefaultHandheldPlatformDetector(k => k == "SteamDeck" ? "1" : null);
            var desktopDetector = new DefaultHandheldPlatformDetector(_ => null);

            Assert.That(deckDetector.IsHandheld, Is.True);
            Assert.That(desktopDetector.IsHandheld, Is.False);
        }
    }
}
