using System;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Party;

namespace ZeroEngine.Tests.Character
{
    public sealed class PartyTrailTests
    {
        [Test]
        public void SamplesBothLegsAndRetainsTheCorner()
        {
            var trail = new PartyTrail(64, 0.1f);
            trail.Record(Vector3.zero);
            trail.Record(Vector3.right * 1.25f);
            trail.Record(new Vector3(1.25f, 0, 1));
            Assert.That(trail.Sample(.5f).z, Is.EqualTo(.5f).Within(.0001f));
            Assert.That(trail.Sample(1.5f).x, Is.EqualTo(.75f).Within(.0001f));
            Assert.That(trail.Sample(1.5f).z, Is.Zero.Within(.0001f));
        }

        [Test]
        public void StationaryFramesDoNotPushOutHistory()
        {
            var t = new PartyTrail(32, .1f);
            t.Reset(Vector3.zero);
            t.Record(Vector3.forward * 2);
            for (int i = 0; i < 100; i++) t.Record(Vector3.forward * 2);
            Assert.That(t.Sample(1).z, Is.EqualTo(1).Within(.001f));
        }

        [Test]
        public void WrapAndWarpAreBounded()
        {
            var t = new PartyTrail(8, .25f);
            for (int i = 0; i < 48; i++) t.Record(Vector3.forward * i * .25f);
            Assert.That(t.Sample(100).z, Is.EqualTo(10).Within(.001f));
            t.Record(Vector3.left * 500);
            Assert.AreEqual(Vector3.left * 500, t.Sample(1));
        }

        [Test]
        public void RejectsInvalidGeometry()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new PartyTrail(1));
            var t = new PartyTrail();
            Assert.Throws<InvalidOperationException>(() => t.Sample(1));
            Assert.Throws<ArgumentOutOfRangeException>(() => t.Record(new Vector3(float.NaN,0,0)));
            Assert.Throws<ArgumentOutOfRangeException>(() => t.Sample(-1));
        }
    }
}
