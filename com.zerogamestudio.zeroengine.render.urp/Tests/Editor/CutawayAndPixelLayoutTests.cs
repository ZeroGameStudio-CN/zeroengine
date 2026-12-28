using System;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Render.Urp;
using ZeroEngine.Render.Urp.Cutaway;

namespace ZeroEngine.Render.Tests
{
    [TestFixture]
    public sealed class CutawayAndPixelLayoutTests
    {
        [Test]
        public void CutawayTransitionKernel_RetargetReversesSmoothlyAndCompletesWithoutDrift()
        {
            var kernel = new CutawayTransitionKernel();
            kernel.Retarget(0.14f, 1f, CutawayTransitionStyle.CubicEaseOut);
            var mid = kernel.Advance(0.35f);

            kernel.Retarget(1f, 1f, CutawayTransitionStyle.SineEaseInOut);
            Assert.That(kernel.CurrentVisibility, Is.EqualTo(mid));
            Assert.That(kernel.Advance(0.1f), Is.GreaterThan(mid));
            Assert.That(kernel.Advance(1f), Is.EqualTo(1f));
            Assert.That(kernel.IsTransitioning, Is.False);

            kernel.Reset(0.5f);
            Assert.That(kernel.CurrentVisibility, Is.EqualTo(0.5f));
            Assert.That(kernel.TargetVisibility, Is.EqualTo(0.5f));
            Assert.Throws<ArgumentOutOfRangeException>(() => kernel.Advance(-0.1f));
            Assert.Throws<ArgumentOutOfRangeException>(() => kernel.Retarget(1.5f, 0.2f, CutawayTransitionStyle.Linear));
        }

        [Test]
        public void PixelCharacterLayout_ProjectionCanShrinkWhileOldModesStayNative()
        {
            var native = new Vector2(192f, 192f);
            var anchor = new Vector2(.5f, .0625f);
            var position = new Vector2(600f, 218f);
            var projected = new PixelCharacterLayout(position, native, 24f, 6, anchor, PixelCharacterScaleMode.Projected);
            Assert.That(projected.DisplayScale, Is.EqualTo(.125f));
            Assert.That(projected.PixelScale, Is.EqualTo(1));
            Assert.That(projected.Size.x, Is.EqualTo(24f));
            Assert.That((projected.Foot - position).magnitude, Is.LessThan(.72f));
            foreach (var mode in new[] { PixelCharacterScaleMode.NativeInteger, PixelCharacterScaleMode.Continuous })
                Assert.That(new PixelCharacterLayout(position, native, 24f, 6, anchor, mode).Size, Is.EqualTo(native));
            Assert.That(new PixelCharacterLayout(position, native, 1800f, 6, anchor, PixelCharacterScaleMode.Projected)
                .DisplayScale, Is.EqualTo(6f));
        }

        [Test]
        public void PixelCharacterLayout_SupportsNativeIntegerAndContinuousScale()
        {
            var integerLayout = new PixelCharacterLayout(new Vector2(640.2f, 286.7f), new Vector2(21, 48), 95.0148f, 6);
            Assert.That(integerLayout.PixelScale, Is.EqualTo(2));
            Assert.That(integerLayout.DisplayScale, Is.EqualTo(2f));
            Assert.That(integerLayout.Rect, Is.EqualTo(new Vector4(619, 287, 42, 96)));
            Assert.That(integerLayout.Foot, Is.EqualTo(new Vector2(640, 287)));

            var continuousLayout = new PixelCharacterLayout(
                new Vector2(640.2f, 286.7f),
                new Vector2(128, 128),
                190.71967f,
                6,
                new Vector2(0.5f, 0.25f),
                PixelCharacterScaleMode.Continuous);
            Assert.That(continuousLayout.PixelScale, Is.EqualTo(1));
            Assert.That(continuousLayout.Size.y, Is.EqualTo(190.71967f).Within(0.001f));
        }

        [Test]
        public void CinematicImpactPulse_SamplesAndReleasesCameraRegistration()
        {
            var host = new GameObject("ZE_CinematicImpactTestCamera");
            try
            {
                var camera = host.AddComponent<Camera>();
                host.transform.SetPositionAndRotation(new Vector3(0f, 0f, -10f), Quaternion.identity);

                using (var pulse = new CinematicImpactFeature.Pulse(camera))
                {
                    Assert.That(pulse.IsActive, Is.False);
                    Assert.That(pulse.HasDomain, Is.False);

                    pulse.Sample(Vector3.zero, 0.5f, 0.8f, 0.3f, Color.white, CinematicImpactFeature.ImpactShape.BladeCut, 30f);
                    pulse.SampleDomain(0.4f, 0.7f);
                    Assert.That(pulse.IsActive, Is.True);
                    Assert.That(pulse.HasDomain, Is.True);
                }

                var nullPulse = new CinematicImpactFeature.Pulse(null);
                nullPulse.Sample(Vector3.zero, 0.5f, 0.8f, 0.3f, Color.white);
                Assert.That(nullPulse.IsActive, Is.False);
                nullPulse.Dispose();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void CinematicImpactPulse_DestroyedCameraDisposalReleasesRegistryEntry()
        {
            var host = new GameObject("ZE_RetiredCinematicImpactCamera");
            var camera = host.AddComponent<Camera>();
            var registry = (System.Collections.IDictionary)typeof(CinematicImpactFeature.Pulse)
                .GetField("Cameras", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                ?.GetValue(null);
            Assert.That(registry, Is.Not.Null);

            using var pulse = new CinematicImpactFeature.Pulse(camera);
            try
            {
                UnityEngine.Object.DestroyImmediate(host);
                pulse.Dispose();
                Assert.That(registry.Contains(camera), Is.False);
            }
            finally
            {
                registry.Remove(camera);
            }
        }
    }
}
