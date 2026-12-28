using System;
using NUnit.Framework;

namespace ZeroEngine.Audio.Tests
{
    public sealed class InteriorAcousticsTests
    {
        [TestCase(30)]
        [TestCase(60)]
        [TestCase(144)]
        public void OutdoorDoorwayAndRoomRemainDistinct(int hz)
        {
            var sound = new InteriorAcoustics();
            float dt = 1f / hz;
            for (int i = 0; i < hz; i++) sound.Advance(-3, 0, 0, dt);
            Assert.AreEqual(1, sound.Exterior);
            Assert.AreEqual(0, sound.Interior);
            Assert.That(sound.Cutoff, Is.GreaterThan(19000));
            for (int i = 0; i < hz; i++) sound.Advance(.5f, 0, 1, dt);
            Assert.That(sound.Exterior, Is.InRange(.29f, .81f));
            float middle = sound.Cutoff;
            for (int i = 0; i < hz; i++) sound.Advance(4.5f, 1.5f, 1, dt);
            Assert.That(sound.Interior, Is.GreaterThan(.99f));
            Assert.That(sound.ThroughRoof, Is.GreaterThan(.97f));
            Assert.That(sound.Exterior, Is.InRange(.035f, .08f));
            Assert.That(sound.Cutoff, Is.InRange(1150f, 1350f));
            Assert.Less(sound.Cutoff, middle);
            for (int i = 0; i < hz; i++) sound.Advance(-4, 0, 0, dt);
            Assert.That(sound.Exterior, Is.GreaterThan(.999f));
            Assert.That(sound.ThroughRoof, Is.LessThan(.01f));
        }

        [Test]
        public void CrossingOutsideTheLintelDoesNotMuffleRain()
        {
            var sound = new InteriorAcoustics();
            for (int i = 0; i < 80; i++) sound.Advance(-.3f, 3, 1, .04f);
            Assert.Zero(sound.Shelter);
            sound.Advance(3, 0, 0, .04f);
            Assert.That(sound.Shelter, Is.InRange(.15f, .48f));
            float old = sound.Shelter;
            sound.Advance(-5, 0, 0, 0);
            Assert.AreEqual(old, sound.Shelter);
            Assert.Throws<ArgumentException>(() => sound.Advance(float.NaN, 0, 1, .02f));
        }
    }
}
