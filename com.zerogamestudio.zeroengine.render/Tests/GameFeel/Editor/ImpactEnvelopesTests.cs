using NUnit.Framework;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class ImpactEnvelopesTests
    {
        [Test]
        public void RecoilStartsAndEndsAtRestWithAShorterReturnSwing()
        {
            Assert.That(ImpactEnvelopes.DirectionalRecoil(0f), Is.Zero);
            Assert.That(ImpactEnvelopes.DirectionalRecoil(.16f), Is.EqualTo(1f).Within(.00001f));
            Assert.That(ImpactEnvelopes.DirectionalRecoil(.44f), Is.Zero.Within(.00001f));
            Assert.That(ImpactEnvelopes.DirectionalRecoil(.62f), Is.EqualTo(-.21f).Within(.00001f));
            Assert.That(ImpactEnvelopes.DirectionalRecoil(1f), Is.Zero);
            Assert.That(ImpactEnvelopes.DirectionalRecoil(float.NaN), Is.Zero);
        }

        [Test]
        public void FlashAndCameraImpulseReturnToNeutral()
        {
            Assert.That(ImpactEnvelopes.FlashRemaining(0f), Is.EqualTo(1f));
            Assert.That(ImpactEnvelopes.FlashRemaining(.25f), Is.EqualTo(.421875f));
            Assert.That(ImpactEnvelopes.FlashRemaining(1f), Is.Zero);
            Assert.That(ImpactEnvelopes.CameraImpulse(0f, 1.6f), Is.Zero);
            Assert.That(ImpactEnvelopes.CameraImpulse(.18f, 1.6f), Is.GreaterThan(0f));
            Assert.That(ImpactEnvelopes.CameraImpulse(.45f, 1.6f), Is.LessThan(0f));
            Assert.That(ImpactEnvelopes.CameraImpulse(1f, 1.6f), Is.Zero);
        }

        [Test]
        public void SolidFlashWeight_HoldsPeakThenDecaysCubicallyToZero()
        {
            Assert.That(ImpactEnvelopes.SolidFlashWeight(0f, 0.03f, 0.11f), Is.EqualTo(1f));
            Assert.That(ImpactEnvelopes.SolidFlashWeight(0.03f, 0.03f, 0.11f), Is.EqualTo(1f));
            Assert.That(ImpactEnvelopes.SolidFlashWeight(0.07f, 0.03f, 0.11f), Is.EqualTo(0.125f).Within(1e-5f));
            Assert.That(ImpactEnvelopes.SolidFlashWeight(0.11f, 0.03f, 0.11f), Is.Zero);
            Assert.That(ImpactEnvelopes.SolidFlashWeight(float.NaN, 0.03f, 0.11f), Is.Zero);
            Assert.That(ImpactEnvelopes.SolidFlashWeight(0.01f, 0.03f, 0f), Is.Zero);
        }

        [Test]
        public void SoftCompressAndDominanceWeight_AreMonotonicBoundedAndDirectionPreserving()
        {
            float a = ImpactEnvelopes.SoftCompress(0.10f, 0.38f);
            float b = ImpactEnvelopes.SoftCompress(0.40f, 0.38f);
            float c = ImpactEnvelopes.SoftCompress(2.50f, 0.38f);
            Assert.That(a, Is.GreaterThan(0f).And.LessThan(b));
            Assert.That(b, Is.LessThan(c));
            Assert.That(c, Is.LessThan(0.38f));
            Assert.That(ImpactEnvelopes.SoftCompress(-0.40f, 0.38f), Is.EqualTo(-b).Within(1e-6f));
            Assert.That(ImpactEnvelopes.SoftCompress(float.NaN, 0.38f), Is.Zero);

            ImpactEnvelopes.SoftCompressVector(0.6f, 0.8f, 0f, 0.5f, out float mx, out float my, out float mz);
            Assert.That(mz, Is.Zero);
            Assert.That(mx / my, Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(mx * mx + my * my, Is.LessThan(0.25f).And.GreaterThan(0.20f));

            ImpactEnvelopes.SoftCompressVector(3f, 4f, 0f, 0.5f, out float ox, out float oy, out float oz);
            Assert.That(oz, Is.Zero);
            Assert.That(ox / oy, Is.EqualTo(0.75f).Within(1e-5f));
            Assert.That(ox * ox + oy * oy, Is.LessThanOrEqualTo(0.25f + 1e-6f));

            Assert.That(ImpactEnvelopes.DominanceWeight(1f, 2f), Is.EqualTo(1f));
            Assert.That(ImpactEnvelopes.DominanceWeight(0.25f, 2f), Is.EqualTo(0.0625f).Within(1e-6f));
            Assert.That(ImpactEnvelopes.DominanceWeight(-0.2f, 2f), Is.Zero);
        }

        [Test]
        public void SoftCompressVector_HandlesExtremeAndSubMicroMagnitudesSafely()
        {
            ImpactEnvelopes.SoftCompressVector(3e25f, 4e25f, 0f, 0.5f, out float hx, out float hy, out float hz);
            Assert.That(hz, Is.Zero);
            Assert.That(hx, Is.EqualTo(0.3f).Within(1e-5f));
            Assert.That(hy, Is.EqualTo(0.4f).Within(1e-5f));

            ImpactEnvelopes.SoftCompressVector(3e-7f, 4e-7f, 0f, 1e-8f, out float tx, out float ty, out float tz);
            Assert.That(tz, Is.Zero);
            float tinyMag = (float)System.Math.Sqrt((double)tx * tx + (double)ty * ty);
            Assert.That(tinyMag, Is.LessThanOrEqualTo(1e-8f + 1e-13f).And.GreaterThan(0.9e-8f));
        }
    }
}
