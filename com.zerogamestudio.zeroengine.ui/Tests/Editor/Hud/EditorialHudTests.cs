using System;
using System.IO;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.Hud;
using ZeroEngine.UI.Toast;
using ToastApi = ZeroEngine.UI.Toast.Toast;

namespace ZeroEngine.UI.Tests.Editor.Hud
{
    public sealed class EditorialHudTests
    {
        private GameObject rootGo;
        private Canvas canvas;

        [SetUp]
        public void SetUp()
        {
            EditorialHudCoord.Reset();
            ToastApi.ClearAllHolds();
            ToastApi.ClearAll();

            rootGo = new GameObject("EditorialHudTestCanvas", typeof(RectTransform), typeof(Canvas));
            canvas = rootGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            var rt = (RectTransform)rootGo.transform;
            rt.sizeDelta = new Vector2(1920f, 1080f);
        }

        [TearDown]
        public void TearDown()
        {
            ToastApi.ClearAllHolds();
            ToastApi.ClearAll();
            EditorialHudCoord.Reset();
            if (rootGo) UnityEngine.Object.DestroyImmediate(rootGo);
        }

        [Test]
        public void EditorialHudCoord_RespectsMobileClearance_AndShiftsBelowActiveComms()
        {
            var pcSafe = new Rect(0f, 0f, 1920f, 1080f);
            var mobileSafe = new Rect(0f, 0f, 2400f, 1080f);

            float pcNormal = EditorialHudCoord.ComputeTopCenterScreenY(pcSafe, mobile: false, shiftBelowComms: false);
            float pcFallbackShift = EditorialHudCoord.ComputeTopCenterScreenY(pcSafe, mobile: false, shiftBelowComms: true);
            float mobileNormal = EditorialHudCoord.ComputeTopCenterScreenY(mobileSafe, mobile: true, shiftBelowComms: false);
            float mobileFallbackShift = EditorialHudCoord.ComputeTopCenterScreenY(mobileSafe, mobile: true, shiftBelowComms: true);

            Assert.That(pcNormal, Is.EqualTo(1012f).Within(0.5f));
            Assert.That(pcFallbackShift, Is.LessThan(pcNormal - 120f));
            Assert.That(mobileNormal, Is.LessThanOrEqualTo(mobileSafe.yMax - 244f));
            Assert.That(mobileFallbackShift, Is.LessThan(mobileNormal - 120f));

            EditorialHudCoord.ReportActiveCommsBottomScreenY(880f);
            float liveShift = EditorialHudCoord.ComputeTopCenterScreenY(pcSafe, mobile: false, shiftBelowComms: true);
            Assert.That(liveShift, Is.EqualTo(864f).Within(0.5f));
        }

        [Test]
        public void CommsBannerHost_RunsStandaloneWithoutDialogueFramework_LocksApertureAndHoldsTopCenter()
        {
            var host = CommsBannerHost.Create(canvas.transform, EditorialHudTheme.CreateDefault());
            var tex = new Texture2D(150, 150, TextureFormat.RGBA32, false);
            var pixels = new Color32[150 * 150];
            for (int y = 0; y < 130; y++)
            {
                for (int x = 35; x < 115; x++)
                    pixels[y * 150 + x] = new Color32(200, 180, 160, 255);
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            var sprite = Sprite.Create(tex, new Rect(0f, 0f, 150f, 150f), new Vector2(0.5f, 0.5f), 100f);

            try
            {
                var shortReq = new CommsBannerRequest("Lin", "Short.", sprite, new Color(0.91f, 0.79f, 0.57f, 1f), charactersPerSecond: 0f);
                var handle1 = host.ShowLine(in shortReq);
                Assert.That(handle1, Is.Not.Null);
                Assert.That(host.IsVisible, Is.True);
                Assert.That(ToastApi.IsAnchorHeld(ToastAnchor.TopCenter), Is.True,
                    "Active CommsBannerHost must hold TopCenter so normal toasts defer.");
                Assert.That(EditorialHudCoord.ActiveCommsBottomScreenY.HasValue, Is.True);

                host.Tick(0.5f, 0.016f);
                Vector2 shortSize = host.CardRect.sizeDelta;
                Vector2 shortMaskPos = host.PortraitMaskRect.anchoredPosition;
                Vector2 shortMaskSize = host.PortraitMaskRect.sizeDelta;

                // Atomic replacement with a multi-line sentence must preserve fixed card width and portrait aperture.
                var longReq = new CommsBannerRequest(
                    "Robo",
                    "This is a significantly longer transmission intended to wrap onto a second line without shifting the portrait aperture horizontally.",
                    sprite,
                    new Color(0.56f, 0.72f, 0.55f, 1f),
                    charactersPerSecond: 0f);
                var handle2 = host.ShowLine(in longReq);
                Assert.That(handle2, Is.Not.Null);
                host.Tick(0.8f, 0.016f);

                Assert.That(host.CardRect.sizeDelta.x, Is.EqualTo(shortSize.x).Within(0.5f),
                    "Fixed-width portrait comms card must not drift horizontally between short and long lines.");
                Assert.That(host.PortraitMaskRect.sizeDelta, Is.EqualTo(shortMaskSize),
                    "Portrait aperture size must stay locked.");
                Assert.That(host.PortraitMaskRect.anchoredPosition.x, Is.EqualTo(shortMaskPos.x).Within(0.5f),
                    "Portrait aperture X must stay locked.");

                // Disposing the superseded handle must not dismiss the newer active line.
                handle1.Dispose();
                Assert.That(host.HasActiveLine, Is.True);
                Assert.That(ToastApi.IsAnchorHeld(ToastAnchor.TopCenter), Is.True);

                // Disposing the active handle immediately releases the TopCenter hold.
                handle2.Dispose();
                Assert.That(host.HasActiveLine, Is.False);
                Assert.That(ToastApi.IsAnchorHeld(ToastAnchor.TopCenter), Is.False,
                    "Disposing active comms line must release TopCenter hold immediately.");
                Assert.That(EditorialHudCoord.ActiveCommsBottomScreenY.HasValue, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(sprite);
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void CommsBannerPlate_ResolveActorPalette_PreservesLuminanceAndWashBounds()
        {
            CommsBannerPlate.ResolveActorPalette(Color.white, out var ivoryAccent, out var ivoryName, out float ivoryWash);
            Assert.That(ivoryAccent.r, Is.EqualTo(250f / 255f).Within(0.01f));
            Assert.That(ivoryName.a, Is.EqualTo(1f));
            Assert.That(ivoryWash, Is.EqualTo(0.10f).Within(0.005f));

            CommsBannerPlate.ResolveActorPalette(new Color(0.553f, 0.733f, 0.553f, 1f), out var sageAccent, out _, out float sageWash);
            Assert.That(sageAccent.g, Is.GreaterThan(sageAccent.r + 0.10f));
            Assert.That(sageWash, Is.InRange(0.15f, 0.20f));
        }

        [Test]
        public void EmergencyBannerView_ProgressesThroughAllStages_AndDisposesCleanly()
        {
            var opts = EmergencyBannerOptions.CreateDefault("ANOMALOUS EXIT");
            using (var banner = new EmergencyBannerView(canvas.transform, opts))
            {
                Assert.That(banner.IsVisible, Is.False);

                // Horizon ignition beat
                banner.Advance(0.03f);
                Assert.That(banner.IsVisible, Is.True);
                Assert.That(banner.PortBadgeAlpha, Is.EqualTo(0f));
                Assert.That(banner.StarboardBadgeAlpha, Is.EqualTo(0f));

                // Alternating wing badge hard-blink beat
                banner.Advance(0.16f);
                Assert.That(banner.PortBadgeAlpha, Is.EqualTo(1f));
                Assert.That(banner.StarboardBadgeAlpha, Is.EqualTo(0f));

                // Steady state
                banner.Advance(0.50f);
                Assert.That(banner.IsVisible, Is.True);
                Assert.That(banner.PortBadgeAlpha, Is.EqualTo(1f));
                Assert.That(banner.StarboardBadgeAlpha, Is.EqualTo(1f));
                Assert.That(banner.TitleLabel.rectTransform.localScale, Is.EqualTo(Vector3.one));

                // Exit collapse
                banner.Advance(0.95f);
                Assert.That(banner.PortBadgeAlpha, Is.EqualTo(0f));
                Assert.That(banner.StarboardBadgeAlpha, Is.EqualTo(0f));

                // Completion hides banner
                banner.Advance(1.0f);
                Assert.That(banner.IsVisible, Is.False);
            }
        }

        [Test]
        public void EditorialToastPresenter_CreatesDefaultSettingsAndArbitratesSlots()
        {
            var settings = EditorialToastPresenter.CreateDefaultSettings();
            try
            {
                Assert.That(settings.MaxVisible, Is.EqualTo(5));
                Assert.That(settings.ShowInterval, Is.EqualTo(0f).Within(0.001f));
                Assert.That(settings.OverflowPolicy, Is.EqualTo(ToastOverflowPolicy.ReplaceLowestPriority));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(settings);
            }

            var topCenterGo = new GameObject("TopCenter", typeof(RectTransform), typeof(ToastContainer));
            var topRightGo = new GameObject("TopRight", typeof(RectTransform), typeof(ToastContainer));
            var bottomCenterGo = new GameObject("BottomCenter", typeof(RectTransform), typeof(ToastContainer));
            topCenterGo.transform.SetParent(canvas.transform, false);
            topRightGo.transform.SetParent(canvas.transform, false);
            bottomCenterGo.transform.SetParent(canvas.transform, false);

            var topCenter = topCenterGo.GetComponent<ToastContainer>();
            var topRight = topRightGo.GetComponent<ToastContainer>();
            var bottomCenter = bottomCenterGo.GetComponent<ToastContainer>();
            topCenter.Configure(ToastAnchor.TopCenter, (RectTransform)topCenterGo.transform, null);
            topRight.Configure(ToastAnchor.TopRight, (RectTransform)topRightGo.transform, null);
            bottomCenter.Configure(ToastAnchor.BottomCenter, (RectTransform)bottomCenterGo.transform, null);

            var fallback = rootGo.AddComponent<ToastRootPresenter>();
            var presenter = rootGo.AddComponent<EditorialToastPresenter>();
            var theme = EditorialHudTheme.CreateDefault();
            theme.IsMilestoneRequest = req => string.Equals(req.TextKey, "MilestoneDemo", StringComparison.Ordinal);

            presenter.Bind(canvas, fallback, null, topCenter, topRight, bottomCenter, theme, active: true);
            Assert.That(presenter.IsEditorialModeActive, Is.True);

            var milestone = ToastApi.Show(new ToastRequest
            {
                Message = "AREA CLEARED",
                TextKey = "MilestoneDemo",
                Anchor = ToastAnchor.TopCenter,
                Severity = ToastSeverity.Success,
                Duration = 3f
            });
            var callout = ToastApi.Show(new ToastRequest
            {
                Message = "Hidden passage revealed",
                Anchor = ToastAnchor.TopCenter,
                Severity = ToastSeverity.Info,
                Duration = 3f
            });
            var telemetry = ToastApi.Show(new ToastRequest
            {
                Message = "Syncing telemetry...",
                Anchor = ToastAnchor.TopRight,
                Severity = ToastSeverity.Info,
                Duration = float.PositiveInfinity
            });

            Assert.That(milestone, Is.Not.Null);
            Assert.That(callout, Is.Not.Null);
            Assert.That(telemetry, Is.Not.Null);
            Assert.That(topCenter.ItemRoot.childCount, Is.EqualTo(2));
            Assert.That(topRight.ItemRoot.childCount, Is.EqualTo(1));

            // Critical error replaces milestone in main slot and suppresses secondary callout.
            var critical = ToastApi.Show(new ToastRequest
            {
                Message = "Storage write failed",
                Anchor = ToastAnchor.TopCenter,
                Severity = ToastSeverity.Error,
                Duration = 3f
            });
            Assert.That(critical, Is.Not.Null);
            Assert.That(milestone.IsDismissed, Is.True);
        }

        [Test]
        public void HudModuleSources_HaveZeroPixelCrushersOrGameDependencies()
        {
            string hudDir = Path.GetFullPath("Packages/com.zerogamestudio.zeroengine.ui/Runtime/UI/Hud");
            if (!Directory.Exists(hudDir))
                Assert.Ignore("Package runtime source directory not mapped at Packages/com.zerogamestudio.zeroengine.ui.");

            foreach (var file in Directory.GetFiles(hudDir, "*.cs", SearchOption.AllDirectories))
            {
                string text = File.ReadAllText(file);
                StringAssert.DoesNotContain("PixelCrushers", text, $"{Path.GetFileName(file)} must not depend on PixelCrushers.");
                StringAssert.DoesNotContain("DialogueSystem", text, $"{Path.GetFileName(file)} must not depend on DialogueSystem.");
                StringAssert.DoesNotContain("namespace POB", text, $"{Path.GetFileName(file)} must remain project-agnostic.");
            }
        }
    }
}
