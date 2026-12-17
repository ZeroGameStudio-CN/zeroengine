using System;
using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class BodyVisualSilhouetteCacheTests
    {
        [Test]
        public void TryQuantizeRelativeUv_RigidTranslationWithJitter_ProducesIdenticalQuantizedValue()
        {
            const float invSize = 0.5f;
            Assert.That(BodyVisual.TryQuantizeRelativeUv(1.25f, 1.0f, invSize, out long q0), Is.True);
            // ShakeMixer translates both sprite and bounds center by the same (dx, dy) with +/-1e-6 float noise.
            Assert.That(BodyVisual.TryQuantizeRelativeUv(1.25f + 0.37f + 1e-6f, 1.0f + 0.37f, invSize, out long q1), Is.True);
            Assert.That(BodyVisual.TryQuantizeRelativeUv(1.25f - 2.13f - 1e-6f, 1.0f - 2.13f, invSize, out long q2), Is.True);
            Assert.That(q1, Is.EqualTo(q0));
            Assert.That(q2, Is.EqualTo(q0));
        }

        [Test]
        public void TryQuantizeRelativeUv_RelativeLayerShiftExceedingEighthTexel_ChangesQuantizedValue()
        {
            // 1/256 texel in UV space = 0.00390625; 1/2048 = 0.00048828125 (1/8th texel).
            Assert.That(BodyVisual.TryQuantizeRelativeUv(1.0f, 1.0f, 1.0f, out long q0), Is.True);
            Assert.That(BodyVisual.TryQuantizeRelativeUv(1.001f, 1.0f, 1.0f, out long q1), Is.True);
            Assert.That(q1, Is.Not.EqualTo(q0));
        }

        [Test]
        public void TryQuantizeRelativeUv_NonFiniteOrExtremeValues_FailClosed()
        {
            Assert.That(BodyVisual.TryQuantizeRelativeUv(float.NaN, 0f, 1f, out _), Is.False);
            Assert.That(BodyVisual.TryQuantizeRelativeUv(float.PositiveInfinity, 0f, 1f, out _), Is.False);
            Assert.That(BodyVisual.TryQuantizeRelativeUv(0f, float.NegativeInfinity, 1f, out _), Is.False);
            Assert.That(BodyVisual.TryQuantizeRelativeUv(100000f, 0f, 1f, out _), Is.False);
        }

        [Test]
        public void DefaultSilhouetteResolution_ClampsAndRestoresCleanly()
        {
            int original = BodyVisual.DefaultSilhouetteResolution;
            try
            {
                BodyVisual.DefaultSilhouetteResolution = 128;
                Assert.That(BodyVisual.DefaultSilhouetteResolution, Is.EqualTo(128));
                BodyVisual.DefaultSilhouetteResolution = 16;
                Assert.That(BodyVisual.DefaultSilhouetteResolution, Is.EqualTo(64));
                BodyVisual.DefaultSilhouetteResolution = 2048;
                Assert.That(BodyVisual.DefaultSilhouetteResolution, Is.EqualTo(512));
            }
            finally
            {
                BodyVisual.DefaultSilhouetteResolution = original;
            }
        }
    }
}
