using System;
using NUnit.Framework;
using ZeroEngine.Render.Urp.Cutaway;

namespace ZeroEngine.Render.Tests
{
    public sealed class DoorwayTransitionTests
    {
        [Test]
        public void CrossingTheStreetDoesNotOpenTheShop()
        {
            var door = new DoorwayTransition(1.27f, 3.62f);
            for (int i = 0; i <= 120; i++) door.Advance(-5f + i / 12f, -3.81f, false, .025f);
            for (int i = 0; i <= 60; i++) door.Advance(2.56f, 0f, false, .05f);
            Assert.IsFalse(door.Active);
        }

        [TestCase(30, 3.1f)]
        [TestCase(60, 5.3f)]
        [TestCase(120, 5.3f)]
        public void OpenAheadOfFeetAndReverseWithoutSnapping(int hz, float speed)
        {
            var d = new DoorwayTransition(1.27f, 3.71f);
            float dt = 1f / hz;
            for (float depth = -4f; depth < 0f; depth += speed * dt)
                d.Advance(.45f, depth, false, dt);
            Assert.That(d.Door, Is.GreaterThan(.97f));
            Assert.That(d.Reveal, Is.GreaterThan(.63f));
            Assert.Less(d.CameraWeight, d.Reveal);
            for (int i = 0; i < hz * 4; i++) d.Advance(2.41f, 1.95f, true, dt);
            Assert.AreEqual(1f, d.CameraWeight);
            for (int i = 0; i < hz * 5; i++)
            {
                float last = d.CameraWeight;
                d.Advance(.1f, i < hz ? -2.45f + 1.96f * (float)Math.Sin(i * dt * 8) : -4.3f, false, dt);
                Assert.That(Math.Abs(d.CameraWeight - last), Is.LessThan(1.8f * dt));
            }
            Assert.IsFalse(d.Active);
        }

        [Test]
        public void ResetAndInvalidInputCannotLeakAcrossDoorways()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new DoorwayTransition(0f, 3f));
            var door = new DoorwayTransition(1.26f, 3.63f);
            door.Advance(.1f, 2f, true, .11f);
            Assert.IsTrue(door.Active);
            float before = door.CameraWeight;
            Assert.Throws<ArgumentOutOfRangeException>(() => door.Advance(float.NaN, 0, false, .1f));
            door.Advance(0, -5f, false, 0);
            Assert.AreEqual(before, door.CameraWeight);
            door.Reset();
            Assert.IsFalse(door.Active);
        }
    }
}
