using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Display.Tests
{
    [TestFixture]
    public sealed class CursorServiceTests
    {
        private readonly List<UnityEngine.Object> _createdObjects = new List<UnityEngine.Object>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
            }
            _createdObjects.Clear();
        }

        [TestCase(RuntimePlatform.WindowsEditor, true)]
        [TestCase(RuntimePlatform.WindowsPlayer, true)]
        [TestCase(RuntimePlatform.OSXEditor, true)]
        [TestCase(RuntimePlatform.OSXPlayer, true)]
        [TestCase(RuntimePlatform.LinuxEditor, true)]
        [TestCase(RuntimePlatform.LinuxPlayer, true)]
        [TestCase(RuntimePlatform.Android, false)]
        [TestCase(RuntimePlatform.IPhonePlayer, false)]
        [TestCase(RuntimePlatform.WebGLPlayer, false)]
        public void UnityHardwareCursorBackend_OnlyAllowsDesktopPlatforms(RuntimePlatform platform, bool expectedSupported)
        {
            int setCalls = 0;
            var backend = new UnityHardwareCursorBackend(platform, (_, __, ___) => setCalls++);

            Assert.That(backend.IsSupported, Is.EqualTo(expectedSupported));
            backend.RestoreSystemCursor();
            Assert.That(setCalls, Is.EqualTo(expectedSupported ? 1 : 0));
        }

        [Test]
        public void ResolveFeatureEnabled_CombinesDesktopDefaultAndOverride()
        {
            Assert.That(CursorService.ResolveFeatureEnabled(false, true, true), Is.False);
            Assert.That(CursorService.ResolveFeatureEnabled(true, false, null), Is.False);
            Assert.That(CursorService.ResolveFeatureEnabled(true, true, null), Is.True);
            Assert.That(CursorService.ResolveFeatureEnabled(true, false, true), Is.True);
            Assert.That(CursorService.ResolveFeatureEnabled(true, true, false), Is.False);
        }

        [Test]
        public void CursorLocalizedText_ResolvesExactPrefixFallbackAndValidates()
        {
            var text = new CursorLocalizedText("回退", new[]
            {
                new CursorLocalizedTextEntry("zh-CN", "月"),
                new CursorLocalizedTextEntry("en-US", "Yue"),
            });

            Assert.That(text.Validate(out string reason), Is.True, reason);
            Assert.That(text.Resolve("zh-CN"), Is.EqualTo("月"));
            Assert.That(text.Resolve("EN-us"), Is.EqualTo("Yue"));
            Assert.That(text.Resolve("en"), Is.EqualTo("Yue"));
            Assert.That(text.Resolve("ja-JP"), Is.EqualTo("回退"));

            var dup = new CursorLocalizedText("", new[]
            {
                new CursorLocalizedTextEntry("zh-CN", "一"),
                new CursorLocalizedTextEntry("ZH-cn", "二"),
            });
            Assert.That(dup.Validate(out reason), Is.False);
            Assert.That(reason, Does.Contain("duplicated"));

            var empty = new CursorLocalizedText("");
            Assert.That(empty.Validate(out reason), Is.False);
        }

        [Test]
        public void CursorCatalogAsset_ValidatesStylesParticlesAndConstraints()
        {
            Texture2D tex = CreateTex(32, 32);
            CursorCatalogAsset catalog = CreateValidCatalog(tex);
            Assert.That(catalog.ValidateConfiguration(out string reason), Is.True, reason);

            // Duplicate style ID fails
            var badDup = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(badDup);
            badDup.ConfigureRuntime(
                "Yue",
                CursorBuiltInIds.ParticleNoneId,
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }),
                    new CursorStyleEntry("Yue", new CursorLocalizedText("系统"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>());
            Assert.That(badDup.ValidateConfiguration(out reason), Is.False);
            Assert.That(reason, Does.Contain("duplicated"));

            // Negative hotspot fails
            var badHotspot = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(badHotspot);
            badHotspot.ConfigureRuntime(
                "Yue",
                "",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }, hotspot: new Vector2(-1f, 0f)),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>());
            Assert.That(badHotspot.ValidateConfiguration(out reason), Is.False);
            Assert.That(reason, Does.Contain("hotspot"));

            // Missing system cursor fails
            var noSys = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(noSys);
            noSys.ConfigureRuntime(
                "Yue",
                "",
                new[] { new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }) },
                Array.Empty<CursorParticleEntry>());
            Assert.That(noSys.ValidateConfiguration(out reason), Is.False);
            Assert.That(reason, Does.Contain("system cursor"));
        }

        [Test]
        public void CursorStateStack_ResolvesPriorityTieBreakerAndSuspensions()
        {
            var stack = new CursorStateStack();
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Default));

            Assert.That(stack.SetScopeState("hover", CursorSemanticState.Hover, priority: 10), Is.True);
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Hover));

            Assert.That(stack.SetScopeState("enemy", CursorSemanticState.Aim, priority: 20), Is.True);
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Aim));

            // Equal priority tie-breaker favors latest push
            Assert.That(stack.SetScopeState("grab", CursorSemanticState.Grab, priority: 20), Is.True);
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Grab));

            Assert.That(stack.ClearScope("grab"), Is.True);
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Aim));

            // Gamepad hiding overrides all states
            Assert.That(stack.SetHiddenByGamepad(true), Is.True);
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Hidden));
            Assert.That(stack.SetHiddenByGamepad(false), Is.True);
            Assert.That(stack.ActiveState, Is.EqualTo(CursorSemanticState.Aim));

            // Focus / wallpaper suspension flags
            Assert.That(stack.ShouldSuspendCustomCursor, Is.False);
            stack.SetFocused(false);
            Assert.That(stack.ShouldSuspendCustomCursor, Is.True);
            stack.SetFocused(true);
            stack.SetWallpaperSuspended(true);
            Assert.That(stack.ShouldSuspendCustomCursor, Is.True);
        }

        [Test]
        public void CursorService_AllowsIndependentStyleAndParticleSelectionIncludingSystemDefault()
        {
            Texture2D yueTex = CreateTex(32, 32);
            Texture2D linTex = CreateTex(32, 32);
            Sprite yueSprite = CreateSprite(10, 10);
            Sprite linSprite = CreateSprite(10, 10);

            CursorCatalogAsset catalog = CreateValidCatalog(yueTex, linTex, yueSprite, linSprite);
            var backend = new FakeHardwareCursorBackend(supported: true);
            var particles = new FakeParticlePresenter();
            var store = new InMemoryCursorSettingsStore();

            using (var service = new CursorService(backend, settingsStore: store, particlePresenter: particles, enabledByDefault: true))
            {
                service.Initialize(catalog);

                // Default style is Yue, default particle is MatchCursor -> pairs with YueStar
                Assert.That(service.EffectiveStyleId, Is.EqualTo("Yue"));
                Assert.That(service.EffectiveParticlePresetId, Is.EqualTo(CursorBuiltInIds.ParticleMatchCursorId));
                Assert.That(backend.LastTexture, Is.SameAs(yueTex));
                Assert.That(particles.IsPlaying, Is.True);
                Assert.That(particles.LastSprite, Is.SameAs(yueSprite));

                // Independently pick LinPlum particles while keeping Yue cursor
                int setCursorCountBefore = backend.SetCursorCalls;
                Assert.That(service.SelectParticlePreset("LinPlum", persist: true), Is.True);
                Assert.That(service.EffectiveStyleId, Is.EqualTo("Yue"));
                Assert.That(service.EffectiveParticlePresetId, Is.EqualTo("LinPlum"));
                Assert.That(particles.LastSprite, Is.SameAs(linSprite));
                Assert.That(backend.SetCursorCalls, Is.EqualTo(setCursorCountBefore),
                    "Changing only particle preset should not redundantly re-apply hardware cursor.");

                // Independently pick SystemDefault cursor while keeping LinPlum particles active!
                Assert.That(service.SelectStyle(CursorBuiltInIds.SystemDefaultStyleId, persist: true), Is.True);
                Assert.That(service.EffectiveStyleId, Is.EqualTo(CursorBuiltInIds.SystemDefaultStyleId));
                Assert.That(backend.LastTexture, Is.Null);
                Assert.That(particles.IsPlaying, Is.True);
                Assert.That(particles.LastSprite, Is.SameAs(linSprite));

                // Switch particle to None -> particles stop while system cursor stays active
                Assert.That(service.SelectParticlePreset(CursorBuiltInIds.ParticleNoneId, persist: true), Is.True);
                Assert.That(particles.IsPlaying, Is.False);

                // Verify persistence recorded the latest independent pair
                Assert.That(store.TryLoad(out CursorPreferences saved), Is.True);
                Assert.That(saved.StyleId, Is.EqualTo(CursorBuiltInIds.SystemDefaultStyleId));
                Assert.That(saved.ParticlePresetId, Is.EqualTo(CursorBuiltInIds.ParticleNoneId));
            }
        }

        [Test]
        public void CursorService_EvaluatesUnlocksFallsBackWithoutErasingSavedPreferenceAndPromotesOnRefresh()
        {
            Texture2D yueTex = CreateTex(32, 32);
            Texture2D linTex = CreateTex(32, 32);
            Sprite yueSprite = CreateSprite(10, 10);
            Sprite linSprite = CreateSprite(10, 10);

            CursorCatalogAsset catalog = CreateValidCatalog(yueTex, linTex, yueSprite, linSprite, lockLin: true);
            var backend = new FakeHardwareCursorBackend(supported: true);
            var particles = new FakeParticlePresenter();
            var store = new InMemoryCursorSettingsStore();
            // Simulate player had previously selected Lin on Slot 1, then switched to fresh Slot 2 where Lin is locked.
            store.Save(new CursorPreferences("MsLin", "LinPlum"));
            int savesBeforeInit = store.SaveCount;

            var evaluator = new MutableUnlockEvaluator();

            using (var service = new CursorService(backend, settingsStore: store, unlockEvaluator: evaluator, particlePresenter: particles))
            {
                service.Initialize(catalog);

                // Effective falls back safely to Yue & MatchCursor (or default), but Selected preserves saved preference
                Assert.That(service.SelectedStyleId, Is.EqualTo("MsLin"));
                Assert.That(service.EffectiveStyleId, Is.EqualTo("Yue"));
                Assert.That(service.SelectedParticlePresetId, Is.EqualTo("LinPlum"));
                Assert.That(service.EffectiveParticlePresetId, Is.EqualTo(CursorBuiltInIds.ParticleMatchCursorId));
                Assert.That(store.SaveCount, Is.EqualTo(savesBeforeInit), "Fallback must not clobber stored preference.");

                // Locked selection attempt is rejected
                Assert.That(service.SelectStyle("MsLin"), Is.False);
                Assert.That(service.SelectParticlePreset("LinPlum"), Is.False);

                // UI options expose lock status and reason
                IReadOnlyList<CursorOptionView> allStyles = service.GetStyleOptions("zh-CN", includeLocked: true);
                CursorOptionView linOption = FindOption(allStyles, "MsLin");
                Assert.That(linOption.IsUnlocked, Is.False);
                Assert.That(linOption.LockReason, Does.Contain("林"));

                IReadOnlyList<CursorOptionView> unlockedOnly = service.GetStyleOptions("zh-CN", includeLocked: false);
                Assert.That(unlockedOnly.Count, Is.EqualTo(2)); // SystemDefault + Yue

                // Now unlock MsLin style & LinPlum particle (e.g. affinity reached 30 / switched back to Slot 1)
                evaluator.UnlockedIds.Add("MsLin");
                evaluator.UnlockedIds.Add("LinPlum");
                service.RefreshUnlockState();

                Assert.That(service.EffectiveStyleId, Is.EqualTo("MsLin"));
                Assert.That(service.EffectiveParticlePresetId, Is.EqualTo("LinPlum"));
                Assert.That(backend.LastTexture, Is.SameAs(linTex));
                Assert.That(particles.LastSprite, Is.SameAs(linSprite));
            }
        }

        [Test]
        public void CursorService_AnimatesMultiFrameAndAppliesSemanticStateOverrides()
        {
            Texture2D f0 = CreateTex(32, 32);
            Texture2D f1 = CreateTex(32, 32);
            Texture2D aimTex = CreateTex(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                new[]
                {
                    new CursorStyleEntry(
                        "Yue",
                        new CursorLocalizedText("月"),
                        directFrames: new[] { f0, f1 },
                        frameInterval: 0.1f,
                        hotspot: new Vector2(1, 1),
                        stateOverrides: new List<CursorStateFrameOverride>
                        {
                            new CursorStateFrameOverride(
                                CursorSemanticState.Aim,
                                directFrames: new[] { aimTex },
                                hotspot: new Vector2(16, 16))
                        }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>());

            var backend = new FakeHardwareCursorBackend(supported: true);
            using (var service = new CursorService(backend))
            {
                service.Initialize(catalog);
                Assert.That(service.IsAnimating, Is.True);
                Assert.That(backend.LastTexture, Is.SameAs(f0));

                service.Tick(0.11f);
                Assert.That(backend.LastTexture, Is.SameAs(f1));
                Assert.That(service.ActiveFrameIndex, Is.EqualTo(1));

                service.Tick(0.11f);
                Assert.That(backend.LastTexture, Is.SameAs(f0));
                Assert.That(service.ActiveFrameIndex, Is.EqualTo(0));

                // Push Aim semantic state -> switches to Aim override texture & hotspot
                service.SetSemanticState("enemy_hover", CursorSemanticState.Aim, priority: 10);
                Assert.That(backend.LastTexture, Is.SameAs(aimTex));
                Assert.That(backend.LastHotspot, Is.EqualTo(new Vector2(16, 16)));
                Assert.That(service.IsAnimating, Is.False);

                // Clear Aim -> returns to Yue animated cursor
                service.ClearSemanticState("enemy_hover");
                Assert.That(backend.LastTexture, Is.SameAs(f0));
                Assert.That(service.IsAnimating, Is.True);

                // Gamepad hiding hides cursor and restores on return
                service.SetHiddenByGamepad(true);
                Assert.That(backend.IsVisible, Is.False);
                service.SetHiddenByGamepad(false);
                Assert.That(backend.IsVisible, Is.True);
            }

            // Dispose always restores system cursor
            Assert.That(backend.LastTexture, Is.Null);
        }

        [Test]
        public void CursorService_DisposesStaleAsyncLoadsAndReleasesLeasesOnSwitchOrDispose()
        {
            Texture2D texA = CreateTex(32, 32);
            Texture2D texB = CreateTex(32, 32);
            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "StyleA",
                "",
                new[]
                {
                    new CursorStyleEntry("StyleA", new CursorLocalizedText("A"), frameAssetKeys: new[] { "key_a" }),
                    new CursorStyleEntry("StyleB", new CursorLocalizedText("B"), frameAssetKeys: new[] { "key_b" }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("Sys"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>());

            var provider = new ControllableAsyncAssetProvider();
            var backend = new FakeHardwareCursorBackend(supported: true);

            var leaseA = new TrackingDisposable();
            var leaseB = new TrackingDisposable();

            var service = new CursorService(backend, assetProvider: provider);
            service.Initialize(catalog);

            // While StyleA is still loading, rapidly switch to StyleB
            Assert.That(service.SelectStyle("StyleB", persist: false), Is.True);

            // Resolve StyleB first -> applied cleanly
            provider.CompleteFrames("key_b", new CursorLoadedFramesResult(new[] { texB }, lease: leaseB));
            Assert.That(backend.LastTexture, Is.SameAs(texB));
            Assert.That(leaseB.Disposed, Is.False);

            // Late completion of stale StyleA -> ignored and lease immediately disposed
            provider.CompleteFrames("key_a", new CursorLoadedFramesResult(new[] { texA }, lease: leaseA));
            Assert.That(backend.LastTexture, Is.SameAs(texB));
            Assert.That(leaseA.Disposed, Is.True);

            // Dispose service -> releases active leaseB and restores system cursor
            service.Dispose();
            Assert.That(leaseB.Disposed, Is.True);
            Assert.That(backend.LastTexture, Is.Null);
        }

        [Test]
        public void CursorService_AllowsIndependentThreeLayerSelectionIncludingSystemDefaultWithAccessory()
        {
            Texture2D yueTex = CreateTex(32, 32);
            Sprite yueSprite = CreateSprite(10, 10);
            Sprite charmV = CreateSprite(32, 32);
            Sprite charmYue = CreateSprite(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                CursorBuiltInIds.ParticleMatchCursorId,
                CursorBuiltInIds.AccessoryNoneId,
                new[]
                {
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { yueTex }, defaultParticlePresetId: "YueStar", defaultAccessoryId: "CharmYue"),
                },
                new[]
                {
                    new CursorParticleEntry(CursorBuiltInIds.ParticleNoneId, new CursorLocalizedText("关闭"), isDisabledPreset: true),
                    new CursorParticleEntry(CursorBuiltInIds.ParticleMatchCursorId, new CursorLocalizedText("跟随鼠标"), followActiveCursorStyle: true),
                    new CursorParticleEntry("YueStar", new CursorLocalizedText("月华星芒"), profile: new CursorParticleProfile { Enabled = true }, directSprite: yueSprite),
                },
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("无挂件"), isDisabledAccessory: true),
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryMatchCursorId, new CursorLocalizedText("跟随鼠标"), followActiveCursorStyle: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("小 V"), directFrames: new[] { charmV }, profile: new CursorAccessoryProfile { Enabled = true }),
                    new CursorAccessoryEntry("CharmYue", new CursorLocalizedText("小月"), directFrames: new[] { charmYue }, profile: new CursorAccessoryProfile { Enabled = true }),
                });

            var backend = new FakeHardwareCursorBackend(supported: true);
            var particles = new FakeParticlePresenter();
            var accessories = new FakeAccessoryPresenter();
            var store = new InMemoryCursorSettingsStore();

            using (var service = new CursorService(
                backend,
                settingsStore: store,
                particlePresenter: particles,
                enabledByDefault: true,
                accessoryPresenter: accessories))
            {
                service.Initialize(catalog);

                Assert.That(service.EffectiveStyleId, Is.EqualTo("Yue"));
                Assert.That(service.EffectiveAccessoryId, Is.EqualTo(CursorBuiltInIds.AccessoryNoneId));
                Assert.That(service.IsAccessoryShowing, Is.False);

                // Select CharmV independently -> does NOT re-apply hardware cursor
                int setCallsBefore = backend.SetCursorCalls;
                Assert.That(service.SelectAccessory("CharmV", persist: true), Is.True);
                Assert.That(service.EffectiveAccessoryId, Is.EqualTo("CharmV"));
                Assert.That(service.IsAccessoryShowing, Is.True);
                Assert.That(accessories.LastActiveFrames[0], Is.SameAs(charmV));
                Assert.That(backend.SetCursorCalls, Is.EqualTo(setCallsBefore));

                // Switch pointer to SystemDefault -> OS pointer restored while CharmV stays active!
                Assert.That(service.SelectStyle(CursorBuiltInIds.SystemDefaultStyleId, persist: true), Is.True);
                Assert.That(backend.LastTexture, Is.Null);
                Assert.That(service.IsAccessoryShowing, Is.True);
                Assert.That(accessories.LastActiveFrames[0], Is.SameAs(charmV));

                // Click notifies both accessory & particle presenters
                service.NotifyPrimaryClick(new Vector2(400f, 300f));
                Assert.That(accessories.ClickCount, Is.EqualTo(1));

                // MatchCursor accessory follows Yue's DefaultAccessoryId and hides on SystemDefault
                Assert.That(service.SelectAccessory(CursorBuiltInIds.AccessoryMatchCursorId, persist: true), Is.True);
                Assert.That(service.IsAccessoryShowing, Is.False);
                Assert.That(service.SelectStyle("Yue", persist: true), Is.True);
                Assert.That(service.IsAccessoryShowing, Is.True);
                Assert.That(accessories.LastActiveFrames[0], Is.SameAs(charmYue));

                // Saved preferences persist all 3 layers independently
                Assert.That(store.TryLoad(out CursorPreferences saved), Is.True);
                Assert.That(saved.StyleId, Is.EqualTo("Yue"));
                Assert.That(saved.AccessoryId, Is.EqualTo(CursorBuiltInIds.AccessoryMatchCursorId));
            }

            Assert.That(accessories.IsShowing, Is.False);
        }

        [Test]
        public void CursorService_EvaluatesAccessoryUnlocksAndPromotesOnRefresh()
        {
            Texture2D yueTex = CreateTex(32, 32);
            Sprite charmLocked = CreateSprite(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                CursorBuiltInIds.AccessoryNoneId,
                new[]
                {
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { yueTex }),
                },
                Array.Empty<CursorParticleEntry>(),
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("无挂件"), isDisabledAccessory: true),
                    new CursorAccessoryEntry(
                        "CharmYue",
                        new CursorLocalizedText("小月"),
                        directFrames: new[] { charmLocked },
                        profile: new CursorAccessoryProfile { Enabled = true },
                        unlockRule: new CursorUnlockRule(
                            CursorUnlockKind.Custom,
                            "npc_affinity",
                            "Yue",
                            10,
                            new CursorLocalizedText("与月好感度达到 10 解锁"))),
                });

            var backend = new FakeHardwareCursorBackend(supported: true);
            var accessories = new FakeAccessoryPresenter();
            var store = new InMemoryCursorSettingsStore();
            store.Save(new CursorPreferences("Yue", "", "CharmYue"));
            int savesBefore = store.SaveCount;
            var evaluator = new MutableUnlockEvaluator();

            using (var service = new CursorService(
                backend,
                settingsStore: store,
                unlockEvaluator: evaluator,
                accessoryPresenter: accessories))
            {
                service.Initialize(catalog);

                Assert.That(service.SelectedAccessoryId, Is.EqualTo("CharmYue"));
                Assert.That(service.EffectiveAccessoryId, Is.EqualTo(CursorBuiltInIds.AccessoryNoneId));
                Assert.That(service.IsAccessoryShowing, Is.False);
                Assert.That(store.SaveCount, Is.EqualTo(savesBefore));

                Assert.That(service.SelectAccessory("CharmYue"), Is.False);
                CursorOptionView opt = FindOption(service.GetAccessoryOptions("zh-CN", includeLocked: true), "CharmYue");
                Assert.That(opt.IsUnlocked, Is.False);
                Assert.That(opt.LockReason, Does.Contain("月"));

                evaluator.UnlockedIds.Add("CharmYue");
                service.RefreshUnlockState();
                Assert.That(service.EffectiveAccessoryId, Is.EqualTo("CharmYue"));
                Assert.That(service.IsAccessoryShowing, Is.True);
            }
        }

        [Test]
        public void CursorService_TransitionsPointerIntoStationaryIdleAnimationAndSnapsBackOnMoveOrClick()
        {
            Texture2D activeFrame = CreateTex(32, 32);
            Texture2D idle0 = CreateTex(32, 32);
            Texture2D idle1 = CreateTex(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                new[]
                {
                    new CursorStyleEntry(
                        "Yue",
                        new CursorLocalizedText("月"),
                        directFrames: new[] { activeFrame },
                        directIdleFrames: new[] { idle0, idle1 },
                        idleDelaySeconds: 1.0f,
                        idleFrameInterval: 0.2f),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("系统默认"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>());

            var backend = new FakeHardwareCursorBackend(supported: true);
            using (var service = new CursorService(backend))
            {
                service.Initialize(catalog);
                Assert.That(service.IsPointerIdle, Is.False);
                Assert.That(service.IsAnimating, Is.False);
                Assert.That(backend.LastTexture, Is.SameAs(activeFrame));

                var parked = new CursorPointerSample(true, new Vector2(500f, 500f));
                service.Tick(0.1f, parked); // seed initial position
                service.Tick(0.5f, parked);
                Assert.That(service.IsPointerIdle, Is.False);

                // Cross idleDelaySeconds (1.0s) -> switches to idle0 and starts idle animation
                service.Tick(0.6f, parked);
                Assert.That(service.IsPointerIdle, Is.True);
                Assert.That(service.IsAnimating, Is.True);
                Assert.That(backend.LastTexture, Is.SameAs(idle0));

                // Advance idle frame interval -> advances to idle1
                service.Tick(0.22f, parked);
                Assert.That(backend.LastTexture, Is.SameAs(idle1));

                // Moving pointer snaps immediately back to crisp active frame
                service.Tick(0.02f, new CursorPointerSample(true, new Vector2(540f, 500f)));
                Assert.That(service.IsPointerIdle, Is.False);
                Assert.That(service.IsAnimating, Is.False);
                Assert.That(backend.LastTexture, Is.SameAs(activeFrame));
            }
        }

        [Test]
        public void CursorService_DisposesStaleAsyncAccessoryLoadsAndReleasesLeasesOnSwitchOrDispose()
        {
            Texture2D tex = CreateTex(32, 32);
            Sprite spriteA = CreateSprite(32, 32);
            Sprite spriteB = CreateSprite(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                "CharmA",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { tex }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("Sys"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>(),
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("None"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmA", new CursorLocalizedText("A"), frameAssetKeys: new[] { "acc_a" }),
                    new CursorAccessoryEntry("CharmB", new CursorLocalizedText("B"), frameAssetKeys: new[] { "acc_b" }),
                });

            var provider = new ControllableAsyncAssetProvider();
            var backend = new FakeHardwareCursorBackend(supported: true);
            var accessories = new FakeAccessoryPresenter();
            var leaseA = new TrackingDisposable();
            var leaseB = new TrackingDisposable();

            var service = new CursorService(backend, assetProvider: provider, accessoryPresenter: accessories);
            service.Initialize(catalog);

            Assert.That(service.SelectAccessory("CharmB", persist: false), Is.True);

            provider.CompleteAccessory("acc_b", new CursorLoadedSpritesResult(new[] { spriteB }, lease: leaseB));
            Assert.That(accessories.IsShowing, Is.True);
            Assert.That(accessories.LastActiveFrames[0], Is.SameAs(spriteB));
            Assert.That(leaseB.Disposed, Is.False);

            provider.CompleteAccessory("acc_a", new CursorLoadedSpritesResult(new[] { spriteA }, lease: leaseA));
            Assert.That(accessories.LastActiveFrames[0], Is.SameAs(spriteB));
            Assert.That(leaseA.Disposed, Is.True);

            service.Dispose();
            Assert.That(leaseB.Disposed, Is.True);
            Assert.That(accessories.IsShowing, Is.False);
        }

        [Test]
        public void CursorService_AnimationsToggle_FreezesHardwareAndAccessoryAnimationsAndPersists()
        {
            Texture2D f0 = CreateTex(32, 32);
            Texture2D f1 = CreateTex(32, 32);
            Texture2D idle0 = CreateTex(32, 32);
            Texture2D idle1 = CreateTex(32, 32);
            Sprite charm = CreateSprite(32, 32);

            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                "CharmV",
                new[]
                {
                    new CursorStyleEntry(
                        "Yue",
                        new CursorLocalizedText("月"),
                        directFrames: new[] { f0, f1 },
                        frameInterval: 0.12f,
                        directIdleFrames: new[] { idle0, idle1 },
                        idleDelaySeconds: 1.0f,
                        idleFrameInterval: 0.2f),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("Sys"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>(),
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("None"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("V"), directFrames: new[] { charm }),
                });

            var store = new InMemoryCursorSettingsStore();
            var backend = new FakeHardwareCursorBackend(supported: true);
            var accessories = new FakeAccessoryPresenter();

            using (var service = new CursorService(backend, settingsStore: store, accessoryPresenter: accessories))
            {
                service.Initialize(catalog);
                Assert.That(service.AnimationsEnabled, Is.True);
                Assert.That(service.IsAnimating, Is.True);
                Assert.That(accessories.LastAnimationsEnabled, Is.True);

                // Disabling animations pins hardware cursor to base frame f0 and stops Tick progression
                Assert.That(service.SetAnimationsEnabled(false, persist: true), Is.True);
                Assert.That(service.AnimationsEnabled, Is.False);
                Assert.That(service.IsAnimating, Is.False);
                Assert.That(backend.LastTexture, Is.SameAs(f0));
                Assert.That(accessories.LastAnimationsEnabled, Is.False);
                Assert.That(store.TryLoad(out CursorPreferences saved) && !saved.AnimationsEnabled, Is.True);

                service.Tick(0.2f, new CursorPointerSample(true, new Vector2(400f, 400f)));
                service.Tick(1.5f, new CursorPointerSample(true, new Vector2(400f, 400f)));
                Assert.That(backend.LastTexture, Is.SameAs(f0));
                Assert.That(service.IsPointerIdle, Is.False);

                // Re-enabling immediately resumes animation
                Assert.That(service.SetAnimationsEnabled(true, persist: false), Is.True);
                Assert.That(service.AnimationsEnabled, Is.True);
                Assert.That(service.IsAnimating, Is.True);
                Assert.That(accessories.LastAnimationsEnabled, Is.True);
                service.Tick(0.15f, new CursorPointerSample(true, new Vector2(420f, 400f)));
                Assert.That(backend.LastTexture, Is.SameAs(f1));
            }
        }

        [Test]
        public void CursorService_AccessoryElasticityToggle_UpdatesPresenterAndPersistsIndependently()
        {
            Texture2D f0 = CreateTex(32, 32);
            Sprite charm = CreateSprite(32, 32);
            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                "CharmV",
                new[]
                {
                    new CursorStyleEntry("Yue", new CursorLocalizedText("月"), directFrames: new[] { f0 }),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("Sys"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>(),
                new[]
                {
                    new CursorAccessoryEntry(CursorBuiltInIds.AccessoryNoneId, new CursorLocalizedText("None"), isDisabledAccessory: true),
                    new CursorAccessoryEntry("CharmV", new CursorLocalizedText("V"), directFrames: new[] { charm }),
                });

            var store = new InMemoryCursorSettingsStore();
            var backend = new FakeHardwareCursorBackend(supported: true);
            var accessories = new FakeAccessoryPresenter();

            using (var service = new CursorService(backend, settingsStore: store, accessoryPresenter: accessories))
            {
                service.Initialize(catalog);
                Assert.That(service.AccessoryElasticityEnabled, Is.True);
                Assert.That(accessories.LastElasticityEnabled, Is.True);
                Assert.That(service.GetTabSettingTitle("en-US"), Is.EqualTo("Cursor"));
                Assert.That(service.GetElasticitySettingTitle("en-US"), Is.EqualTo("Accessory Physics"));

                Assert.That(service.SetAccessoryElasticityEnabled(false, persist: true), Is.True);
                Assert.That(service.AccessoryElasticityEnabled, Is.False);
                Assert.That(accessories.LastElasticityEnabled, Is.False);
                Assert.That(service.AnimationsEnabled, Is.True);
                Assert.That(store.TryLoad(out CursorPreferences saved), Is.True);
                Assert.That(saved.AccessoryElasticityEnabled, Is.False);
                Assert.That(saved.AnimationsEnabled, Is.True);

                Assert.That(service.SetAccessoryElasticityEnabled(true, persist: true), Is.True);
                Assert.That(service.AccessoryElasticityEnabled, Is.True);
                Assert.That(accessories.LastElasticityEnabled, Is.True);
            }
        }

        [Test]
        public void CursorService_PoisedAnimationSequence_SkipsRedundantHardwareSetCursorOnRepeatedHoldFrames()
        {
            Texture2D f0 = CreateTex(32, 32);
            Texture2D f1 = CreateTex(32, 32);
            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);
            catalog.ConfigureRuntime(
                "Yue",
                "",
                "",
                new[]
                {
                    new CursorStyleEntry(
                        "Yue",
                        new CursorLocalizedText("月"),
                        directFrames: new[] { f0, f1, f0, f0, f0 },
                        frameInterval: 0.05f),
                    new CursorStyleEntry(CursorBuiltInIds.SystemDefaultStyleId, new CursorLocalizedText("Sys"), useSystemCursor: true),
                },
                Array.Empty<CursorParticleEntry>(),
                Array.Empty<CursorAccessoryEntry>());

            var backend = new FakeHardwareCursorBackend(supported: true);
            using (var service = new CursorService(backend))
            {
                service.Initialize(catalog);
                Assert.That(backend.SetCursorCalls, Is.EqualTo(1));
                Assert.That(backend.LastTexture, Is.SameAs(f0));

                service.Tick(0.05f); // -> f1
                Assert.That(backend.SetCursorCalls, Is.EqualTo(2));
                Assert.That(backend.LastTexture, Is.SameAs(f1));

                service.Tick(0.05f); // -> f0 (first rest frame)
                Assert.That(backend.SetCursorCalls, Is.EqualTo(3));
                Assert.That(backend.LastTexture, Is.SameAs(f0));

                service.Tick(0.05f); // -> f0 (repeated hold frame -> must skip OS SetCursor!)
                service.Tick(0.05f); // -> f0 (repeated hold frame -> must skip OS SetCursor!)
                service.Tick(0.05f); // -> wraps to index 0 (f0 -> still same reference, skip!)
                Assert.That(backend.SetCursorCalls, Is.EqualTo(3));
                Assert.That(backend.LastTexture, Is.SameAs(f0));

                service.Tick(0.05f); // -> f1 again!
                Assert.That(backend.SetCursorCalls, Is.EqualTo(4));
                Assert.That(backend.LastTexture, Is.SameAs(f1));

                // While hidden (gamepad or semantic Hidden), Tick must not invoke OS SetCursor
                service.SetHiddenByGamepad(true);
                int callsWhileHidden = backend.SetCursorCalls;
                service.Tick(0.05f);
                service.Tick(0.05f);
                Assert.That(backend.SetCursorCalls, Is.EqualTo(callsWhileHidden));
            }
        }

        private Texture2D CreateTex(int width, int height)
        {
            var tex = new Texture2D(width, height, TextureFormat.RGBA32, false);
            _createdObjects.Add(tex);
            return tex;
        }

        private Sprite CreateSprite(int width, int height)
        {
            Texture2D tex = CreateTex(width, height);
            Sprite sprite = Sprite.Create(tex, new Rect(0, 0, width, height), new Vector2(0.5f, 0.5f));
            _createdObjects.Add(sprite);
            return sprite;
        }

        private CursorCatalogAsset CreateValidCatalog(
            Texture2D yueTex,
            Texture2D linTex = null,
            Sprite yueSprite = null,
            Sprite linSprite = null,
            bool lockLin = false)
        {
            var catalog = ScriptableObject.CreateInstance<CursorCatalogAsset>();
            _createdObjects.Add(catalog);

            var styles = new List<CursorStyleEntry>
            {
                new CursorStyleEntry(
                    CursorBuiltInIds.SystemDefaultStyleId,
                    new CursorLocalizedText("系统默认", new[] { new CursorLocalizedTextEntry("en-US", "System Default") }),
                    useSystemCursor: true,
                    category: "Default"),
                new CursorStyleEntry(
                    "Yue",
                    new CursorLocalizedText("月", new[] { new CursorLocalizedTextEntry("en-US", "Yue") }),
                    directFrames: new[] { yueTex },
                    hotspot: new Vector2(1, 1),
                    defaultParticlePresetId: "YueStar",
                    category: "Default"),
            };

            if (linTex != null)
            {
                styles.Add(new CursorStyleEntry(
                    "MsLin",
                    new CursorLocalizedText("林", new[] { new CursorLocalizedTextEntry("en-US", "Ms.Lin") }),
                    directFrames: new[] { linTex },
                    hotspot: new Vector2(1, 1),
                    defaultParticlePresetId: "LinPlum",
                    category: "NPC",
                    unlockRule: lockLin
                        ? new CursorUnlockRule(CursorUnlockKind.Custom, "npc_affinity", "Ms.Lin", 30,
                            new CursorLocalizedText("与林好感度达到 30 解锁"))
                        : new CursorUnlockRule()));
            }

            var particles = new List<CursorParticleEntry>
            {
                new CursorParticleEntry(
                    CursorBuiltInIds.ParticleNoneId,
                    new CursorLocalizedText("关闭", new[] { new CursorLocalizedTextEntry("en-US", "Off") }),
                    isDisabledPreset: true,
                    category: "Default"),
                new CursorParticleEntry(
                    CursorBuiltInIds.ParticleMatchCursorId,
                    new CursorLocalizedText("跟随鼠标", new[] { new CursorLocalizedTextEntry("en-US", "Match Cursor") }),
                    followActiveCursorStyle: true,
                    category: "Default"),
                new CursorParticleEntry(
                    "YueStar",
                    new CursorLocalizedText("银刃星芒"),
                    profile: new CursorParticleProfile { Enabled = true },
                    directSprite: yueSprite,
                    category: "Default"),
            };

            if (linTex != null)
            {
                particles.Add(new CursorParticleEntry(
                    "LinPlum",
                    new CursorLocalizedText("红梅金尘"),
                    profile: new CursorParticleProfile { Enabled = true },
                    directSprite: linSprite,
                    category: "NPC",
                    unlockRule: lockLin
                        ? new CursorUnlockRule(CursorUnlockKind.Custom, "npc_affinity", "Ms.Lin", 15,
                            new CursorLocalizedText("与林好感度达到 15 解锁"))
                        : new CursorUnlockRule()));
            }

            catalog.ConfigureRuntime("Yue", CursorBuiltInIds.ParticleMatchCursorId, styles, particles);
            return catalog;
        }

        private static CursorOptionView FindOption(IReadOnlyList<CursorOptionView> options, string id)
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Id, id, StringComparison.Ordinal))
                    return options[i];
            }
            Assert.Fail($"Option '{id}' not found.");
            return default;
        }

        private sealed class FakeHardwareCursorBackend : IHardwareCursorBackend
        {
            public FakeHardwareCursorBackend(bool supported) => IsSupported = supported;

            public bool IsSupported { get; }
            public Texture2D LastTexture { get; private set; }
            public Vector2 LastHotspot { get; private set; }
            public int SetCursorCalls { get; private set; }
            public int RestoreCalls { get; private set; }
            public bool IsVisible { get; private set; } = true;

            public void SetCursor(Texture2D texture, Vector2 hotspot, CursorMode mode)
            {
                if (!IsSupported) return;
                SetCursorCalls++;
                LastTexture = texture;
                LastHotspot = hotspot;
            }

            public void RestoreSystemCursor()
            {
                if (!IsSupported) return;
                RestoreCalls++;
                LastTexture = null;
                LastHotspot = Vector2.zero;
            }

            public void SetCursorVisible(bool visible)
            {
                if (!IsSupported) return;
                IsVisible = visible;
            }
        }

        private sealed class FakeParticlePresenter : ICursorParticlePresenter
        {
            public bool IsPlaying { get; private set; }
            public CursorParticleProfile LastProfile { get; private set; }
            public Sprite LastSprite { get; private set; }
            public int ClickBurstCount { get; private set; }

            public void Play(CursorParticleProfile profile, Sprite spriteOverride)
            {
                IsPlaying = true;
                LastProfile = profile;
                LastSprite = spriteOverride;
            }

            public void TriggerClickBurst(Vector2 screenPosition)
            {
                ClickBurstCount++;
            }

            public void Stop()
            {
                IsPlaying = false;
                LastProfile = null;
                LastSprite = null;
            }
        }

        private sealed class FakeAccessoryPresenter : ICursorAccessoryPresenter
        {
            public bool IsShowing { get; private set; }
            public CursorAccessoryMotionState CurrentMotionState { get; private set; }
            public int ActiveFrameIndex => 0;
            public CursorAccessoryProfile LastProfile { get; private set; }
            public Sprite[] LastActiveFrames { get; private set; }
            public Sprite[] LastIdleFrames { get; private set; }
            public Sprite[] LastClickFrames { get; private set; }
            public int ClickCount { get; private set; }
            public bool LastAnimationsEnabled { get; private set; } = true;
            public bool LastElasticityEnabled { get; private set; } = true;

            public void SetAnimationsEnabled(bool enabled) => LastAnimationsEnabled = enabled;
            public void SetElasticityEnabled(bool enabled) => LastElasticityEnabled = enabled;

            public void Show(
                CursorAccessoryProfile profile,
                Sprite[] activeFrames,
                Sprite[] idleFrames = null,
                Sprite[] clickFrames = null)
            {
                IsShowing = true;
                CurrentMotionState = CursorAccessoryMotionState.Active;
                LastProfile = profile;
                LastActiveFrames = activeFrames;
                LastIdleFrames = idleFrames;
                LastClickFrames = clickFrames;
            }

            public void TriggerClick()
            {
                ClickCount++;
                CurrentMotionState = CursorAccessoryMotionState.Click;
            }

            public void Hide()
            {
                IsShowing = false;
                CurrentMotionState = CursorAccessoryMotionState.Active;
                LastProfile = null;
                LastActiveFrames = null;
                LastIdleFrames = null;
                LastClickFrames = null;
            }
        }

        private sealed class MutableUnlockEvaluator : ICursorUnlockEvaluator
        {
            public readonly HashSet<string> UnlockedIds = new HashSet<string>(StringComparer.Ordinal);

            public CursorUnlockStatus EvaluateStyle(CursorStyleEntry style, string languageCode)
            {
                if (UnlockedIds.Contains(style.Id))
                    return CursorUnlockStatus.Unlocked;
                return CursorUnlockStatus.Locked(style.UnlockRule.ResolveLockedHint(languageCode, "Locked"));
            }

            public CursorUnlockStatus EvaluateParticle(CursorParticleEntry particle, string languageCode)
            {
                if (UnlockedIds.Contains(particle.Id))
                    return CursorUnlockStatus.Unlocked;
                return CursorUnlockStatus.Locked(particle.UnlockRule.ResolveLockedHint(languageCode, "Locked"));
            }

            public CursorUnlockStatus EvaluateAccessory(CursorAccessoryEntry accessory, string languageCode)
            {
                if (UnlockedIds.Contains(accessory.Id))
                    return CursorUnlockStatus.Unlocked;
                return CursorUnlockStatus.Locked(accessory.UnlockRule.ResolveLockedHint(languageCode, "Locked"));
            }
        }

        private sealed class ControllableAsyncAssetProvider : ICursorAssetProvider
        {
            private readonly Dictionary<string, TaskCompletionSource<CursorLoadedFramesResult>> _frameLoads =
                new Dictionary<string, TaskCompletionSource<CursorLoadedFramesResult>>(StringComparer.Ordinal);
            private readonly Dictionary<string, TaskCompletionSource<CursorLoadedSpritesResult>> _accessoryLoads =
                new Dictionary<string, TaskCompletionSource<CursorLoadedSpritesResult>>(StringComparer.Ordinal);

            public Task<CursorLoadedFramesResult> LoadCursorFramesAsync(
                IReadOnlyList<string> assetKeys,
                CancellationToken cancellationToken)
            {
                string key = assetKeys[0];
                var tcs = new TaskCompletionSource<CursorLoadedFramesResult>();
                _frameLoads[key] = tcs;
                return tcs.Task;
            }

            public Task<CursorLoadedSpriteResult> LoadParticleSpriteAsync(
                string assetKey,
                CancellationToken cancellationToken)
            {
                return Task.FromResult(new CursorLoadedSpriteResult(null));
            }

            public Task<CursorLoadedSpritesResult> LoadAccessorySpritesAsync(
                IReadOnlyList<string> assetKeys,
                CancellationToken cancellationToken)
            {
                string key = assetKeys[0];
                var tcs = new TaskCompletionSource<CursorLoadedSpritesResult>();
                _accessoryLoads[key] = tcs;
                return tcs.Task;
            }

            public void CompleteFrames(string key, CursorLoadedFramesResult result)
            {
                Assert.That(_frameLoads.TryGetValue(key, out TaskCompletionSource<CursorLoadedFramesResult> tcs), Is.True, key);
                tcs.SetResult(result);
            }

            public void CompleteAccessory(string key, CursorLoadedSpritesResult result)
            {
                Assert.That(_accessoryLoads.TryGetValue(key, out TaskCompletionSource<CursorLoadedSpritesResult> tcs), Is.True, key);
                tcs.SetResult(result);
            }
        }

        private sealed class TrackingDisposable : IDisposable
        {
            public bool Disposed { get; private set; }
            public void Dispose() => Disposed = true;
        }
    }
}
