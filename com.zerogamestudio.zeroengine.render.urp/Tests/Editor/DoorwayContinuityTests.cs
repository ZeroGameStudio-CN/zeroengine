using System;
using NUnit.Framework;
using ZeroEngine.Render.Urp.Cutaway;

namespace ZeroEngine.Render.Tests
{
    public sealed class DoorwayContinuityTests
    {
        [Test]
        public void GateCannotReturnBetweenTheViewerAndTheWalker()
        {
            Assert.AreEqual(1, DoorwayTransition.Sightline(5.9f, -.62f, 2.3f, 6.75f));
            Assert.AreEqual(1, DoorwayTransition.Sightline(-9.1f, 2.7f, 2.3f, 6.75f));
            Assert.AreEqual(1, DoorwayTransition.Sightline(6.2f, 2.15f, 2.3f, 6.75f));
            Assert.AreEqual(0, DoorwayTransition.Sightline(7.2f, 10f, 2.3f, 6.75f));
            Assert.AreEqual(0, DoorwayTransition.Sightline(-7.2f, -10f, 2.3f, 6.75f));
            float w = DoorwayTransition.Sightline(8f, 4.3f, 2.3f, 6.75f);
            Assert.That(w, Is.InRange(.4f, .7f));
            Assert.AreEqual(w, DoorwayTransition.Sightline(-4.3f, -8f, 2.3f, 6.75f));
        }

        [TestCase(30)]
        [TestCase(60)]
        [TestCase(120)]
        public void TurningBackRetainsAllThreeContinuousSignals(int hz)
        {
            var d = new DoorwayTransition(1.27f, 3.71f);
            float dt = 1f / hz;
            int partial = 0;
            for (int i = 0; i < hz * 4; i++)
            {
                float at = -4 + 3.27f * (2f - Math.Abs(2f - i * dt));
                float cut = d.Reveal, camera = d.CameraWeight, cover = d.Cover;
                d.Advance(.23f, at, at > .18f, dt);
                if (d.Reveal > .05f && d.Reveal < .95f) partial++;
                Assert.Less(Math.Abs(d.Reveal - cut), dt * 2.32f);
                Assert.Less(Math.Abs(d.CameraWeight - camera), dt * 1.56f);
                Assert.Less(Math.Abs(d.Cover - cover), dt * 3f);
            }
            Assert.Greater(partial, hz * 1.55f);
            for (int i = 0; i < hz * 2; i++) d.Advance(0, -4, false, dt);
            Assert.False(d.Active);
            Assert.Zero(d.Cover);
        }
    }
}
