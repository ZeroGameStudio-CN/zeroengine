using System;
using NUnit.Framework;
using ZeroEngine.Dlc;

#nullable enable

namespace ZeroEngine.Tests.Dlc
{
    public sealed class StorePageLauncherTests
    {
        private sealed class FakeOverlayProvider : IStorePageOverlayProvider
        {
            public StorePlatformKind Platform { get; set; } = StorePlatformKind.Steam;
            public bool IsAvailable { get; set; } = true;
            public bool ShouldSucceed { get; set; } = true;
            public bool ShouldThrow { get; set; }
            public int Calls { get; private set; }
            public uint LastAppId { get; private set; }

            public bool TryOpenOverlay(in StorePageTarget target)
            {
                Calls++;
                LastAppId = target.SteamAppId;
                if (ShouldThrow)
                    throw new InvalidOperationException("Overlay crash");
                return ShouldSucceed;
            }
        }

        private sealed class FakeUrlOpener : IStorePageUrlOpener
        {
            public bool ShouldSucceed { get; set; } = true;
            public int Calls { get; private set; }
            public string LastUrl { get; private set; } = string.Empty;

            public bool TryOpenUrl(string validatedHttpsUrl)
            {
                Calls++;
                LastUrl = validatedHttpsUrl;
                return ShouldSucceed;
            }
        }

        [Test]
        public void Launch_UsesNativeOverlayFirst_AndFallsBackToHttpsBrowserWhenUnavailable()
        {
            var overlay = new FakeOverlayProvider { Platform = StorePlatformKind.Steam, IsAvailable = true, ShouldSucceed = true };
            var browser = new FakeUrlOpener();
            var launcher = new StorePageLauncher(new[] { overlay }, browser);

            StorePageTarget target = StorePageTarget.ForSteamApp(2372330u, StorePageKind.Wishlist, utmSource: "demo_menu");
            StorePageLaunchResult res = launcher.Launch(in target);

            Assert.That(res.Succeeded, Is.True);
            Assert.That(res.Method, Is.EqualTo(StorePageLaunchMethod.NativeOverlay));
            Assert.That(overlay.Calls, Is.EqualTo(1));
            Assert.That(overlay.LastAppId, Is.EqualTo(2372330u));
            Assert.That(browser.Calls, Is.Zero);

            // When overlay is unavailable or throws, falls back to validated HTTPS browser URL with UTM params.
            overlay.ShouldThrow = true;
            StorePageLaunchResult fallback = launcher.Launch(in target);

            Assert.That(fallback.Succeeded, Is.True);
            Assert.That(fallback.Method, Is.EqualTo(StorePageLaunchMethod.ExternalBrowser));
            Assert.That(browser.Calls, Is.EqualTo(1));
            Assert.That(browser.LastUrl, Is.EqualTo("https://store.steampowered.com/app/2372330/?utm_source=demo_menu"));
        }

        [TestCase("http://store.steampowered.com/app/2372330/")]
        [TestCase("javascript:alert(1)")]
        [TestCase("file:///C:/Windows/System32/cmd.exe")]
        [TestCase("steam://run/2372330")]
        [TestCase("https://user:pass@store.steampowered.com/app/2372330/")]
        [TestCase("https://store.steampowered.com/app/2372330/\nInjected")]
        public void Validator_RejectsNonHttpsCredentialsAndInjectionUrls(string unsafeUrl)
        {
            var target = StorePageTarget.ForWebUrl(unsafeUrl);
            bool valid = StorePageUrlValidator.TryBuildValidatedHttpsUrl(in target, out string normalized, out string error);

            Assert.That(valid, Is.False);
            Assert.That(normalized, Is.Empty);
            Assert.That(error, Is.Not.Empty);

            var browser = new FakeUrlOpener();
            var launcher = new StorePageLauncher(null, browser);
            StorePageLaunchResult result = launcher.Launch(in target);
            Assert.That(result.Succeeded, Is.False);
            Assert.That(browser.Calls, Is.Zero);
        }

        [Test]
        public void Validator_EnforcesOptionalHostAllowlist()
        {
            var browser = new FakeUrlOpener();
            var launcher = new StorePageLauncher(
                null,
                browser,
                allowedHosts: new[] { "store.steampowered.com", "store.epicgames.com" });

            var allowed = StorePageTarget.ForWebUrl("https://store.epicgames.com/en-US/p/my-game");
            Assert.That(launcher.Launch(in allowed).Succeeded, Is.True);

            var blocked = StorePageTarget.ForWebUrl("https://evil.example.com/phish");
            StorePageLaunchResult denied = launcher.Launch(in blocked);
            Assert.That(denied.Succeeded, Is.False);
            Assert.That(denied.FailureReason, Does.Contain("allowlist"));
        }
    }
}
