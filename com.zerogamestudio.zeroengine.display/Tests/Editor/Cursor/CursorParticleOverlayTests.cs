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
    public sealed class CursorParticleOverlayTests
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
        public void CursorParticleOverlay_CreatesFixedNonBlockingPoolAndSupportsSpritesAndClickBurst()
        {
            var host = new GameObject("CursorParticleOverlayTestHost");
            _createdObjects.Add(host);

            Texture2D tex = new Texture2D(10, 10, TextureFormat.RGBA32, false);
            _createdObjects.Add(tex);
            Sprite starSprite = Sprite.Create(tex, new Rect(0, 0, 10, 10), new Vector2(0.5f, 0.5f));
            _createdObjects.Add(starSprite);

            var profile = new CursorParticleProfile
            {
                Enabled = true,
                SpawnInterval = 0.08f,
                Lifetime = 0.5f,
                ClickBurstCount = 5,
                ClickBurstSpeed = 80f,
                IdleSpawnMultiplier = 0.5f,
                SpeedEmissionBoost = 2f,
            };

            var overlay = host.AddComponent<CursorParticleOverlay>();
            overlay.Play(profile, starSprite);

            Assert.That(overlay.IsPlaying, Is.True);
            Assert.That(overlay.PoolCapacity, Is.EqualTo(CursorParticleOverlay.DefaultPoolSize));

            Canvas canvas = host.GetComponentInChildren<Canvas>(true);
            Assert.That(canvas, Is.Not.Null);
            Assert.That(canvas.renderMode, Is.EqualTo(RenderMode.ScreenSpaceOverlay));
            Assert.That(canvas.sortingOrder, Is.EqualTo(CursorParticleOverlay.OverlaySortingOrder));
            Assert.That(canvas.GetComponent<GraphicRaycaster>(), Is.Null);

            CanvasGroup group = canvas.GetComponent<CanvasGroup>();
            Assert.That(group.blocksRaycasts, Is.False);
            Assert.That(group.interactable, Is.False);

            Assert.That(canvas.GetComponentsInChildren<Image>(true).Length, Is.Zero,
                "Batched particle overlay should not allocate per-particle Image GameObjects.");
            MaskableGraphic[] batchGraphics = canvas.GetComponentsInChildren<MaskableGraphic>(true);
            Assert.That(batchGraphics.Length, Is.EqualTo(1));
            Assert.That(batchGraphics[0].raycastTarget, Is.False);
            Assert.That(batchGraphics[0].mainTexture, Is.SameAs(starSprite.texture));

            // Step with a primary click inside valid screen bounds -> emits burst + trail particle with custom sprite
            Vector2 center = new Vector2(Mathf.Max(1f, Screen.width * 0.5f), Mathf.Max(1f, Screen.height * 0.5f));
            overlay.Step(0.016f, new CursorPointerSample(true, center, primaryPressedThisFrame: true, primaryHeld: true), true);

            Assert.That(overlay.ActiveParticleCount, Is.GreaterThanOrEqualTo(5));
            Assert.That(overlay.ActiveSprite, Is.SameAs(starSprite));

            // Stop and replay reuses the single Canvas and single batch Graphic without allocating extra objects
            overlay.Stop();
            Assert.That(overlay.IsPlaying, Is.False);
            Assert.That(canvas.gameObject.activeSelf, Is.False);
            Assert.That(overlay.ActiveParticleCount, Is.Zero);

            overlay.Play(profile, starSprite);
            Assert.That(host.GetComponentsInChildren<Canvas>(true).Length, Is.EqualTo(1));
            Assert.That(canvas.GetComponentsInChildren<MaskableGraphic>(true).Length, Is.EqualTo(1));
            Assert.That(canvas.GetComponentsInChildren<Image>(true).Length, Is.Zero);
        }

        [Test]
        public void CursorParticleOverlay_SpeedModulationAcceleratesOnFastMovementAndSlowsWhenIdle()
        {
            var profile = new CursorParticleProfile
            {
                SpawnInterval = 0.1f,
                IdleSpawnMultiplier = 0.4f,
                SpeedEmissionBoost = 2.0f,
            };

            float idleInterval = CursorParticleOverlay.ComputeEffectiveSpawnInterval(profile, 0f, 0.016f, isStationary: true);
            float slowMoveInterval = CursorParticleOverlay.ComputeEffectiveSpawnInterval(profile, 2f, 0.016f, isStationary: false);
            float fastMoveInterval = CursorParticleOverlay.ComputeEffectiveSpawnInterval(profile, 30f, 0.016f, isStationary: false);

            Assert.That(idleInterval, Is.GreaterThan(profile.SpawnInterval));
            Assert.That(fastMoveInterval, Is.LessThan(slowMoveInterval));
            Assert.That(fastMoveInterval, Is.LessThan(profile.SpawnInterval));
        }

        [Test]
        public void CursorCatalogValidator_DetectsMismatchedFrameSizesAndOutOfBoundsHotspots()
        {
            var tex32 = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            var tex16 = new Texture2D(16, 16, TextureFormat.RGBA32, false);
            _createdObjects.Add(tex32);
            _createdObjects.Add(tex16);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "BadStyle",
                "",
                new[]
                {
                    new CursorStyleEntry(
                        "BadStyle",
                        new CursorLocalizedText("Bad"),
                        directFrames: new[] { tex32, tex16 },
                        hotspot: new Vector2(40f, 5f)),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("Sys"), useSystemCursor: true),
                },
                new CursorParticleEntry[0]);

            IReadOnlyList<string> issues = CursorCatalogValidator.ValidateAsset(catalog);
            Assert.That(issues.Any(i => i.Contains("does not match")), Is.True);
            Assert.That(issues.Any(i => i.Contains("outside texture bounds")), Is.True);
        }

        [Test]
        public void CursorHostBehaviour_ConfigureAndDestroyRestoresCleanly()
        {
            var hostGo = new GameObject("CursorHostTest");
            _createdObjects.Add(hostGo);

            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            _createdObjects.Add(tex);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                new CursorParticleEntry[0]);

            int restoreCount = 0;
            var backend = new UnityHardwareCursorBackend(
                RuntimePlatform.WindowsEditor,
                (t, _, __) => { if (t == null) restoreCount++; });

            var host = hostGo.AddComponent<CursorHostBehaviour>();
            CursorService service = host.Configure(catalog, hardwareBackend: backend, customEnabledByDefault: true);
            Assert.That(service, Is.Not.Null);
            Assert.That(service.EffectiveStyleId, Is.EqualTo("Yue"));

            host.Shutdown();
            Assert.That(host.Service, Is.Null);
            Assert.That(restoreCount, Is.GreaterThanOrEqualTo(1));
        }

        [Test]
        public void CursorHostBehaviour_DisablesWhenFeatureOffAndSamplesPointerOncePerFrame()
        {
            var hostGo = new GameObject("CursorHostPerfTest");
            _createdObjects.Add(hostGo);

            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point };
            var starSprite = Sprite.Create(tex, new Rect(0, 0, 32, 32), new Vector2(0.5f, 0.5f));
            _createdObjects.Add(tex);
            _createdObjects.Add(starSprite);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "YueStar",
                "CharmV",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                new[]
                {
                    new CursorParticleEntry("YueStar", new CursorLocalizedText("星辉"), profile: new CursorParticleProfile { Enabled = true }, directSprite: starSprite),
                },
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("无挂件"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("小 V"), directFrames: new[] { starSprite }),
                },
                requirePixelPerfect: true);

            int sampleCalls = 0;
            Vector2 center = new Vector2(Mathf.Max(100f, Screen.width * 0.5f), Mathf.Max(100f, Screen.height * 0.5f));
            var backend = new UnityHardwareCursorBackend(RuntimePlatform.WindowsEditor, (_, __, ___) => { });
            var host = hostGo.AddComponent<CursorHostBehaviour>();

            CursorService service = host.Configure(
                catalog,
                pointerSampleProvider: () => { sampleCalls++; return new CursorPointerSample(true, center); },
                hardwareBackend: backend,
                customEnabledByDefault: false);

            Assert.That(service.IsFeatureEnabled, Is.False);
            Assert.That(host.enabled, Is.False);
            Assert.That(host.AccessoryOverlay.enabled, Is.False);
            Assert.That(host.ParticleOverlay.enabled, Is.False);

            host.StepFrame(0.016f, true);
            Assert.That(sampleCalls, Is.Zero, "Disabled host must not sample pointer.");

            service.SetFeatureEnabledOverride(true);
            Assert.That(host.enabled, Is.True);
            Assert.That(host.AccessoryOverlay.enabled, Is.False, "Host-driven accessory overlay must stay disabled.");
            Assert.That(host.ParticleOverlay.enabled, Is.False, "Host-driven particle overlay must stay disabled.");

            host.StepFrame(0.016f, true);
            Assert.That(sampleCalls, Is.EqualTo(1), "Host should sample pointer once per frame across service and both overlays.");

            service.SetFeatureEnabledOverride(false);
            Assert.That(host.enabled, Is.False);
            host.Shutdown();
        }

        [Test]
        public void CursorCatalogAsset_CachesValidationUntilInvalidatedOrReconfigured()
        {
            var tex = new Texture2D(32, 32, TextureFormat.RGBA32, false);
            _createdObjects.Add(tex);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                new CursorParticleEntry[0]);

            Assert.That(catalog.ValidateConfiguration(out string r1), Is.True, r1);
            Assert.That(catalog.ValidateConfiguration(out string r2), Is.True, r2);
            catalog.InvalidateValidationCache();
            Assert.That(catalog.ValidateConfiguration(out string r3), Is.True, r3);

            catalog.ConfigureRuntime("Missing", "", new CursorStyleEntry[0], new CursorParticleEntry[0]);
            Assert.That(catalog.ValidateConfiguration(out string r4), Is.False);
            Assert.That(r4, Is.Not.Empty);
        }
    }
}
