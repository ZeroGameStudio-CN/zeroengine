using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.Display.Editor;
using ZeroEngine.Display.UI;

namespace ZeroEngine.Display.Tests
{
    [TestFixture]
    public sealed class CursorAccessoryOverlayTests
    {
        private readonly List<Object> _createdObjects = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                    Object.DestroyImmediate(_createdObjects[i]);
            }
            _createdObjects.Clear();
        }

        [Test]
        public void CursorAccessoryOverlay_CreatesPixelPerfectNonBlockingOverlayWithScalerAndIntegerSize()
        {
            var host = new GameObject("CursorAccessoryOverlayHost");
            _createdObjects.Add(host);

            Sprite activeSprite = CreatePointSprite(32, 32);
            var profile = new CursorAccessoryProfile
            {
                Enabled = true,
                PixelScale = 2,
                PixelSnapPosition = true,
                AnchorOffset = new Vector2(20f, -18f),
                FollowSmoothTime = 0f,
            };

            var overlay = host.AddComponent<CursorAccessoryOverlay>();
            overlay.Show(profile, new[] { activeSprite });

            Assert.That(overlay.IsShowing, Is.True);
            Canvas canvas = host.GetComponentInChildren<Canvas>(true);
            Assert.That(canvas, Is.Not.Null);
            Assert.That(canvas.renderMode, Is.EqualTo(RenderMode.ScreenSpaceOverlay));
            Assert.That(canvas.sortingOrder, Is.EqualTo(CursorAccessoryOverlay.OverlaySortingOrder));
            Assert.That(canvas.GetComponent<GraphicRaycaster>(), Is.Null);

            CanvasScaler scaler = canvas.GetComponent<CanvasScaler>();
            Assert.That(scaler, Is.Not.Null);
            Assert.That(scaler.uiScaleMode, Is.EqualTo(CanvasScaler.ScaleMode.ScaleWithScreenSize));
            Assert.That(scaler.referenceResolution, Is.EqualTo(CursorAccessoryOverlay.DefaultReferenceResolution));

            CanvasGroup group = canvas.GetComponent<CanvasGroup>();
            Assert.That(group.blocksRaycasts, Is.False);
            Assert.That(group.interactable, Is.False);

            Vector2 center = new Vector2(Mathf.Max(1f, Screen.width * 0.5f), Mathf.Max(1f, Screen.height * 0.5f));
            overlay.Step(0.016f, new CursorPointerSample(true, center), true);

            Assert.That(overlay.DisplayedSprite, Is.SameAs(activeSprite));
            Assert.That(overlay.CurrentSizeDelta, Is.EqualTo(new Vector2(64f, 64f)));
            Assert.That(overlay.CurrentAnchoredPosition.x, Is.EqualTo(Mathf.Round(overlay.CurrentAnchoredPosition.x)));
            Assert.That(overlay.CurrentAnchoredPosition.y, Is.EqualTo(Mathf.Round(overlay.CurrentAnchoredPosition.y)));

            // Hide and re-show reuses the single Canvas without creating duplicates
            overlay.Hide();
            Assert.That(overlay.IsShowing, Is.False);
            Assert.That(canvas.gameObject.activeSelf, Is.False);

            overlay.Show(profile, new[] { activeSprite });
            Assert.That(host.GetComponentsInChildren<Canvas>(true).Length, Is.EqualTo(1));
        }

        [Test]
        public void CursorAccessoryOverlay_TransitionsBetweenActiveIdleAndClickStatesWithFrameSwap()
        {
            var host = new GameObject("CursorAccessoryStateHost");
            _createdObjects.Add(host);

            Sprite active0 = CreatePointSprite(32, 32);
            Sprite idle0 = CreatePointSprite(32, 32);
            Sprite idle1 = CreatePointSprite(32, 32);
            Sprite click0 = CreatePointSprite(32, 32);

            var profile = new CursorAccessoryProfile
            {
                Enabled = true,
                PixelScale = 2,
                PixelSnapPosition = true,
                IdleDelaySeconds = 1.0f,
                IdleFrameInterval = 0.2f,
                IdleBobAmplitude = 2f,
                IdleBobFrequency = 1.5f,
                ClickBouncePixels = 4f,
                ClickDurationSeconds = 0.16f,
                FollowSmoothTime = 0f,
            };

            var overlay = host.AddComponent<CursorAccessoryOverlay>();
            overlay.Show(profile, new[] { active0 }, new[] { idle0, idle1 }, new[] { click0 });

            Vector2 center = new Vector2(Mathf.Max(1f, Screen.width * 0.5f), Mathf.Max(1f, Screen.height * 0.5f));
            var parked = new CursorPointerSample(true, center);

            overlay.Step(0.1f, parked, true);
            Assert.That(overlay.CurrentMotionState, Is.EqualTo(CursorAccessoryMotionState.Active));
            Assert.That(overlay.DisplayedSprite, Is.SameAs(active0));

            // Park beyond IdleDelaySeconds -> enters Idle and swaps to idle0
            overlay.Step(1.1f, parked, true);
            Assert.That(overlay.CurrentMotionState, Is.EqualTo(CursorAccessoryMotionState.Idle));
            Assert.That(overlay.DisplayedSprite, Is.SameAs(idle0));

            // Advance IdleFrameInterval -> animates to idle1
            overlay.Step(0.22f, parked, true);
            Assert.That(overlay.CurrentMotionState, Is.EqualTo(CursorAccessoryMotionState.Idle));
            Assert.That(overlay.DisplayedSprite, Is.SameAs(idle1));

            // Primary click -> enters Click state with click0 sprite
            overlay.Step(0.016f, new CursorPointerSample(true, center, primaryPressedThisFrame: true, primaryHeld: true), true);
            Assert.That(overlay.CurrentMotionState, Is.EqualTo(CursorAccessoryMotionState.Click));
            Assert.That(overlay.DisplayedSprite, Is.SameAs(click0));

            // After click duration expires while moving -> returns to Active
            overlay.Step(0.2f, new CursorPointerSample(true, center + new Vector2(30f, 0f)), true);
            Assert.That(overlay.CurrentMotionState, Is.EqualTo(CursorAccessoryMotionState.Active));
            Assert.That(overlay.DisplayedSprite, Is.SameAs(active0));
        }

        [Test]
        public void CursorParticleOverlay_ConfiguresBuiltInCanvasScaler()
        {
            var host = new GameObject("CursorParticleScalerHost");
            _createdObjects.Add(host);

            var overlay = host.AddComponent<CursorParticleOverlay>();
            overlay.Play(new CursorParticleProfile { Enabled = true }, null);

            CanvasScaler scaler = host.GetComponentInChildren<CanvasScaler>(true);
            Assert.That(scaler, Is.Not.Null);
            Assert.That(scaler.uiScaleMode, Is.EqualTo(CanvasScaler.ScaleMode.ScaleWithScreenSize));
            Assert.That(scaler.referenceResolution, Is.EqualTo(CursorParticleOverlay.DefaultReferenceResolution));
        }

        [Test]
        public void CursorCatalogValidator_EnforcesRequirePixelPerfectOnStylesAndAccessories()
        {
            var bilinearTex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
            var pointTex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            Sprite bilinearSprite = Sprite.Create(bilinearTex, new Rect(0, 0, 32, 32), new Vector2(0.5f, 0.5f));
            Sprite pointSprite = Sprite.Create(pointTex, new Rect(0, 0, 32, 32), new Vector2(0.5f, 0.5f));
            _createdObjects.Add(bilinearTex);
            _createdObjects.Add(pointTex);
            _createdObjects.Add(bilinearSprite);
            _createdObjects.Add(pointSprite);

            var badCatalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(badCatalog);
            badCatalog.ConfigureRuntime(
                "Yue",
                "",
                "CharmV",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { bilinearTex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                new CursorParticleEntry[0],
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("无挂件"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("小 V"), directFrames: new[] { bilinearSprite }),
                },
                requirePixelPerfect: true);

            IReadOnlyList<string> badIssues = CursorCatalogValidator.ValidateAsset(badCatalog);
            Assert.That(badIssues.Any(i => i.Contains("FilterMode.Point") && i.Contains("Yue")), Is.True);
            Assert.That(badIssues.Any(i => i.Contains("FilterMode.Point") && i.Contains("CharmV")), Is.True);

            var goodCatalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(goodCatalog);
            goodCatalog.ConfigureRuntime(
                "Yue",
                "",
                "CharmV",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { pointTex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                new CursorParticleEntry[0],
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("无挂件"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("小 V"), directFrames: new[] { pointSprite }),
                },
                requirePixelPerfect: true);

            IReadOnlyList<string> goodIssues = CursorCatalogValidator.ValidateAsset(goodCatalog);
            Assert.That(goodIssues, Is.Empty);
        }

        [Test]
        public void CursorHostBehaviour_WiresAccessoryAndParticleOverlaysTogether()
        {
            var hostGo = new GameObject("CursorHostThreeLayerTest");
            _createdObjects.Add(hostGo);

            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            _createdObjects.Add(tex);
            Sprite charm = CreatePointSprite(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                "CharmV",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                new CursorParticleEntry[0],
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("无挂件"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("小 V"), directFrames: new[] { charm }),
                },
                requirePixelPerfect: true);

            var backend = new UnityHardwareCursorBackend(RuntimePlatform.WindowsEditor, (_, __, ___) => { });
            var host = hostGo.AddComponent<CursorHostBehaviour>();
            CursorService service = host.Configure(catalog, hardwareBackend: backend, customEnabledByDefault: true);

            Assert.That(host.AccessoryOverlay, Is.Not.Null);
            Assert.That(host.ParticleOverlay, Is.Not.Null);
            Assert.That(service.IsAccessoryShowing, Is.True);
            Assert.That(host.AccessoryOverlay.IsShowing, Is.True);

            host.Shutdown();
            Assert.That(host.AccessoryOverlay.IsShowing, Is.False);
        }

        [Test]
        public void CursorAccessoryOverlay_PixelTetherLocksEndpointToExactHandPixelAcrossMotionAndStaticMode()
        {
            var host = new GameObject("CursorAccessoryTetherHost");
            _createdObjects.Add(host);

            Sprite activeSprite = CreatePointSprite(32, 32);
            Sprite idleSprite = CreatePointSprite(32, 32);
            var profile = new CursorAccessoryProfile
            {
                Enabled = true,
                PixelScale = 2,
                PixelSnapPosition = true,
                IdleDelaySeconds = 0.8f,
                IdleFrameInterval = 0.2f,
                ClickDurationSeconds = 0.16f,
                ClickCooldownSeconds = 0.3f,
                TetherEnabled = true,
                TetherStartOffset = new Vector2(16f, -16f),
                TetherHandOffset = new Vector2(-22f, 4f),
                TetherSegments = 5,
                TetherSegmentLength = 2.7f,
                TetherGravity = 165f,
                TetherDamping = 0.76f,
                TetherRestPull = 19f,
            };

            Assert.That(profile.Validate(out string reason), Is.True, reason);

            var overlay = host.AddComponent<CursorAccessoryOverlay>();
            overlay.Show(profile, new[] { activeSprite }, new[] { idleSprite });

            Vector2 center = new Vector2(Mathf.Max(100f, Screen.width * 0.5f), Mathf.Max(100f, Screen.height * 0.5f));
            overlay.Step(0.016f, new CursorPointerSample(true, center), true);

            Assert.That(overlay.IsTetherVisible, Is.True);
            Assert.That(overlay.TetherNodeCount, Is.EqualTo(5));
            Assert.That(
                Vector2.Distance(overlay.CurrentTetherEndPosition, overlay.CurrentAnchoredPosition + profile.TetherHandOffset),
                Is.LessThan(0.001f),
                "Terminal tether node must lock dead-on to the accessory fist pixel.");

            // Move rapidly and trigger click -> tether remains strictly locked to exact hand pixel
            for (int i = 1; i <= 10; i++)
            {
                Vector2 moved = center + new Vector2(i * 12f, Mathf.Sin(i) * 14f);
                overlay.Step(0.016f, new CursorPointerSample(true, moved, primaryPressedThisFrame: i == 5), true);
                Assert.That(
                    Vector2.Distance(overlay.CurrentTetherEndPosition, overlay.CurrentAnchoredPosition + profile.TetherHandOffset),
                    Is.LessThan(0.001f));
            }

            // Disable animations -> stays locked in Active frame 0 and calm tether still connects cleanly to hand pixel
            overlay.SetAnimationsEnabled(false);
            overlay.Step(1.2f, new CursorPointerSample(true, center), true);
            Assert.That(overlay.AnimationsEnabled, Is.False);
            Assert.That(overlay.CurrentMotionState, Is.EqualTo(CursorAccessoryMotionState.Active));
            Assert.That(overlay.DisplayedSprite, Is.SameAs(activeSprite));
            Assert.That(overlay.IsTetherVisible, Is.True);
            Assert.That(
                Vector2.Distance(overlay.CurrentTetherEndPosition, overlay.CurrentAnchoredPosition + profile.TetherHandOffset),
                Is.LessThan(0.001f));

            overlay.Hide();
            Assert.That(overlay.IsTetherVisible, Is.False);
        }

        private Sprite CreatePointSprite(int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            _createdObjects.Add(tex);
            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f));
            _createdObjects.Add(sprite);
            return sprite;
        }
    }
}
