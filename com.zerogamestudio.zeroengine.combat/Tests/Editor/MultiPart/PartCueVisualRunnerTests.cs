using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests
{
    public sealed class PartCueVisualRunnerTests
    {
        private sealed class FakeCueSource : ICombatCueSource
        {
            public event Action<CombatCue> CueEmitted;
            public float CueDeltaTime { get; set; } = 0.02f;
            public readonly Dictionary<string, Transform> Parts = new(StringComparer.Ordinal);

            public bool TryGetPartTransform(string slotId, out Transform partTransform)
                => Parts.TryGetValue(slotId, out partTransform);

            public void Emit(CombatCue cue) => CueEmitted?.Invoke(cue);
        }

        private GameObject ownerGo;
        private GameObject partGo;
        private Sprite testSprite;
        private Texture2D testTexture;
        private Material testMaterial;
        private PartCueVisualRunner runner;

        [SetUp]
        public void SetUp()
        {
            ownerGo = new GameObject("TestBossOwner");
            partGo = new GameObject("SwordPart");
            partGo.transform.SetParent(ownerGo.transform, false);

            var spriteGo = new GameObject("Sprite");
            spriteGo.transform.SetParent(partGo.transform, false);
            var sr = spriteGo.AddComponent<SpriteRenderer>();

            testTexture = new Texture2D(4, 4, TextureFormat.RGBA32, false);
            testSprite = Sprite.Create(testTexture, new Rect(0, 0, 4, 4), new Vector2(0.5f, 0.5f), 4f);
            sr.sprite = testSprite;

            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Hidden/InternalErrorShader");
            testMaterial = new Material(shader);
        }

        [TearDown]
        public void TearDown()
        {
            if (runner) UnityEngine.Object.DestroyImmediate(runner.gameObject);
            if (ownerGo) UnityEngine.Object.DestroyImmediate(ownerGo);
            if (testSprite) UnityEngine.Object.DestroyImmediate(testSprite);
            if (testTexture) UnityEngine.Object.DestroyImmediate(testTexture);
            if (testMaterial) UnityEngine.Object.DestroyImmediate(testMaterial);
        }

        [Test]
        public void Acquire_ReusesSingleEphemeralHostPerOwner_AndDrivesOriginAndAfterimageCues()
        {
            var source = new FakeCueSource();
            source.Parts["sword_1"] = partGo.transform;

            runner = PartCueVisualRunner.Acquire(ownerGo.transform, source);
            var second = PartCueVisualRunner.Acquire(ownerGo.transform, source);

            Assert.That(runner, Is.Not.Null);
            Assert.That(second, Is.SameAs(runner));
            Assert.That(runner.gameObject.hideFlags, Is.EqualTo(HideFlags.DontSave));

            var tokenA = new object();
            var tokenB = new object();
            var profile = new PartVisualCueProfile
            {
                EnablePartAfterimages = true,
                AfterimagePartSlots = new[] { "sword_1" },
                AfterimageMaterial = testMaterial,
                AfterimagePoolSize = 8,
                AfterimageDuration = 0.2f,
                AfterimageCaptureInterval = 0.03f,
                MotionTrailSpeedThreshold = 10f,
                AfterimageTint = new Color(1f, 0.3f, 0.2f, 0.9f),
                AfterimageSortingOrderOffset = -1,
                EnableBeamOriginFx = true,
                ChargeRingMaterial = testMaterial,
                ActiveFlareMaterial = testMaterial,
                ChargeRingSize = 2.4f,
                ActiveFlareSize = 1.6f,
                OriginSortingLayerName = "Default",
                OriginSortingOrder = 5
            };

            runner.ActivateProfile(tokenA, profile);

            // Beam anticipate -> active -> end lifecycle
            source.Emit(new CombatCue(1, 1, "beam_anticipate", "sword_1", CombatCuePhase.Anticipate, 0.0, 0.5f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(1));

            runner.Step(0.1f);
            source.Emit(new CombatCue(2, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.1, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(1));

            source.Emit(new CombatCue(3, 1, "beam_end", "sword_1", CombatCuePhase.End, 0.2, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(0));

            // Thrust afterimage capture + natural fade across state exit (DeactivateProfile)
            source.Emit(new CombatCue(4, 1, "part_thrust", "sword_1", CombatCuePhase.Active, 0.3, 0.4f));
            runner.Step(0.05f);
            Assert.That(runner.ActiveAfterimageCount, Is.GreaterThanOrEqualTo(1));

            // Stale token cannot deactivate tokenA
            runner.DeactivateProfile(tokenB);
            source.Emit(new CombatCue(5, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.4, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(1));

            // Real token hides origin visuals immediately while letting existing afterimages fade out naturally
            runner.DeactivateProfile(tokenA);
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(0));
            Assert.That(runner.ActiveAfterimageCount, Is.GreaterThanOrEqualTo(1));

            runner.Step(0.25f);
            Assert.That(runner.ActiveAfterimageCount, Is.EqualTo(0));
        }

        [Test]
        public void InactiveOwner_ClearsActivePresentationAndResetCueClearsImmediately()
        {
            var source = new FakeCueSource();
            source.Parts["sword_1"] = partGo.transform;

            runner = PartCueVisualRunner.Acquire(ownerGo.transform, source);
            var token = new object();
            runner.ActivateProfile(token, new PartVisualCueProfile
            {
                EnablePartAfterimages = true,
                AfterimagePartSlots = new[] { "sword_1" },
                AfterimageMaterial = testMaterial,
                AfterimagePoolSize = 8,
                AfterimageDuration = 0.5f,
                AfterimageCaptureInterval = 0.02f,
                MotionTrailSpeedThreshold = 5f,
                AfterimageTint = Color.white,
                EnableBeamOriginFx = true,
                ChargeRingMaterial = testMaterial,
                ActiveFlareMaterial = testMaterial,
                ChargeRingSize = 2f,
                ActiveFlareSize = 1.5f
            });

            source.Emit(new CombatCue(1, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.0, 0f));
            source.Emit(new CombatCue(2, 1, "part_thrust", "sword_1", CombatCuePhase.Active, 0.0, 0.5f));
            runner.Step(0.04f);
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(1));
            Assert.That(runner.ActiveAfterimageCount, Is.GreaterThanOrEqualTo(1));

            // Owner disabled (e.g. returned to pool bypassing DeactivateProfile) -> auto-clears visuals AND stale profile
            ownerGo.SetActive(false);
            runner.Step(0.02f);
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(0));
            Assert.That(runner.ActiveAfterimageCount, Is.EqualTo(0));

            // Re-enable without ActivateProfile -> stale cues must NOT revive prior state's visuals
            ownerGo.SetActive(true);
            source.Emit(new CombatCue(3, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.1, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(0));

            // Re-activate profile for new state -> presentation_reset while active clears visuals immediately
            runner.ActivateProfile(token, new PartVisualCueProfile
            {
                EnablePartAfterimages = true,
                AfterimagePartSlots = new[] { "sword_1" },
                AfterimageMaterial = testMaterial,
                AfterimagePoolSize = 8,
                AfterimageDuration = 0.5f,
                AfterimageCaptureInterval = 0.02f,
                MotionTrailSpeedThreshold = 5f,
                AfterimageTint = Color.white,
                EnableBeamOriginFx = true,
                ChargeRingMaterial = testMaterial,
                ActiveFlareMaterial = testMaterial,
                ChargeRingSize = 2f,
                ActiveFlareSize = 1.5f
            });
            source.Emit(new CombatCue(4, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.15, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(1));
            source.Emit(new CombatCue(5, 1, "presentation_reset", string.Empty, CombatCuePhase.End, 0.2, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(0));
        }

        [Test]
        public void SameFramePoolReturnAndReuse_ResetCueWhileInactiveClearsProfileSynchronously()
        {
            var source = new FakeCueSource();
            source.Parts["sword_1"] = partGo.transform;

            runner = PartCueVisualRunner.Acquire(ownerGo.transform, source);
            runner.ActivateProfile(new object(), new PartVisualCueProfile
            {
                EnablePartAfterimages = true,
                AfterimagePartSlots = new[] { "sword_1" },
                AfterimageMaterial = testMaterial,
                AfterimagePoolSize = 8,
                AfterimageDuration = 0.5f,
                AfterimageCaptureInterval = 0.02f,
                MotionTrailSpeedThreshold = 5f,
                AfterimageTint = Color.white,
                EnableBeamOriginFx = true,
                ChargeRingMaterial = testMaterial,
                ActiveFlareMaterial = testMaterial,
                ChargeRingSize = 2f,
                ActiveFlareSize = 1.5f
            });

            source.Emit(new CombatCue(1, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.0, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(1));

            // Same-frame pool disable (OnDisable emits presentation_reset synchronously) -> immediate re-enable before Step()
            ownerGo.SetActive(false);
            source.Emit(new CombatCue(2, 1, "presentation_reset", string.Empty, CombatCuePhase.End, 0.01, 0f));
            ownerGo.SetActive(true);

            // Stale profile must remain cleared even though Step() never observed inactive frame
            source.Emit(new CombatCue(3, 1, "beam_active", "sword_1", CombatCuePhase.Active, 0.02, 0f));
            Assert.That(runner.ActiveOriginVisualCount, Is.EqualTo(0));
        }

        private sealed class ThrowingAfterDestroyCueSource : ICombatCueSource
        {
            public event Action<CombatCue> CueEmitted;
            public bool ThrowOnDeltaTime;
            public float CueDeltaTime => ThrowOnDeltaTime ? throw new MissingReferenceException("Destroyed source accessed") : 0.02f;
            public bool TryGetPartTransform(string slotId, out Transform partTransform) { partTransform = null; return false; }
        }

        [Test]
        public void RepeatedOwnerDestroy_RemovesActiveRunnersEntryAndSkipsCueDeltaTimeInLateUpdate()
        {
            int baseline = PartCueVisualRunner.ActiveRunnerCount;
            var lateUpdate = typeof(PartCueVisualRunner).GetMethod(
                "LateUpdate",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(lateUpdate, Is.Not.Null);

            for (int i = 0; i < 4; i++)
            {
                var tempOwner = new GameObject($"TempBoss_{i}");
                var source = new ThrowingAfterDestroyCueSource();
                var tempRunner = PartCueVisualRunner.Acquire(tempOwner.transform, source);
                Assert.That(tempRunner, Is.Not.Null);
                Assert.That(PartCueVisualRunner.ActiveRunnerCount, Is.EqualTo(baseline + 1));

                // Destroy owner first, then invoke LateUpdate while source throws if CueDeltaTime is read.
                UnityEngine.Object.DestroyImmediate(tempOwner);
                source.ThrowOnDeltaTime = true;
                Assert.DoesNotThrow(() => lateUpdate.Invoke(tempRunner, null));

                Assert.That(tempRunner == null, Is.True, "Runner must self-destroy when owner is gone.");
                Assert.That(PartCueVisualRunner.ActiveRunnerCount, Is.EqualTo(baseline),
                    "ActiveRunners must not leak stale entries when owner is destroyed before runner.");
            }
        }
    }
}
