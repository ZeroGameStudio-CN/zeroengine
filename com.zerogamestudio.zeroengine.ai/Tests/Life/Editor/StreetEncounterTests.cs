using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class StreetEncounterTests
    {
        [TestCase(2, 0, -1, 0, EncounterResponse.Yield)]
        [TestCase(1.5f, 0, 1, 0, EncounterResponse.KeepCourse)]
        [TestCase(1.45f, 0, 2, 0, EncounterResponse.KeepCourse)]
        [TestCase(0, 1.28f, 1, 0, EncounterResponse.KeepCourse)]
        [TestCase(1, 1.28f, -1, 0, EncounterResponse.Ease)]
        [TestCase(.8f, 0, -1, 0, EncounterResponse.Contact)]
        public void PerBodyPredictionIsRotationInvariant(float x, float z, float vx, float vz, EncounterResponse expected)
        {
            var self = new StreetBody(0, 0, 1, 0, .5f, .675f);
            var body = new StreetBody(x, z, vx, vz, .5f, .675f);
            var result = StreetEncounter.Predict(self, body, 1.2f);
            Assert.AreEqual(expected, result.Response);
            var rotated = StreetEncounter.Predict(new StreetBody(0, 0, 0, 1, .5f, .675f),
                new StreetBody(-z, x, -vz, vx, .5f, .675f), 1.2f);
            Assert.AreEqual(result.Response, rotated.Response);
            Assert.AreEqual(result.ClosingSpeed, rotated.ClosingSpeed, .001f);
        }

        [Test]
        public void GuardAndBridgeDoNotMoveForInvisibleTraffic()
        {
            var guard = new StreetBody(0, 0, 0, 0, .45f, .65f, 1, true);
            var runner = new StreetBody(2, 0, -4, 0, .45f, .65f, 1);
            Assert.AreEqual(EncounterResponse.Hold, StreetEncounter.Predict(guard, runner, 1).Response);
            Assert.AreEqual(EncounterResponse.KeepCourse, StreetEncounter.Predict(guard, runner, 1, false).Response);
            var boat = new StreetBody(0, 0, 0, 0, .8f, .9f, 2);
            Assert.AreEqual(EncounterResponse.KeepCourse, StreetEncounter.Predict(guard, boat, 1).Response);
            Assert.Throws<ArgumentOutOfRangeException>(() => StreetEncounter.Predict(guard, default, 1));
        }

        [Test]
        public void DelayedDamageIsAttributedOnceEvenAfterRestore()
        {
            var pair = new ContactEpisode(3, 8);
            Assert.True(pair.Observe(10, true));
            Assert.False(pair.Observe(11, false));
            Assert.False(pair.Observe(12, true));
            pair.Observe(13, false);
            var restored = new ContactEpisode(3, 8, pair.Capture());
            Assert.True(restored.CanAttribute(1, 18));
            Assert.True(restored.Acknowledge(1, 18));
            Assert.False(new ContactEpisode(3, 8, restored.Capture()).Acknowledge(1, 19));
            Assert.True(restored.Observe(20, true));
            Assert.False(restored.Acknowledge(1, 21));
            restored.Observe(22, false);
            Assert.False(restored.Acknowledge(2, 29));
        }

        [Test]
        public void HistoryKeepsOnlyCurrentReceiptWatermark()
        {
            var pair = new ContactEpisode(3, 8);
            for (int i = 0; i < 5000; i++)
            {
                Assert.True(pair.Observe(i * 12, true));
                Assert.True(pair.Acknowledge(i + 1, i * 12 + 1));
                Assert.DoesNotThrow(() => new ContactEpisode(3, 8, pair.Capture()));
                pair.Observe(i * 12 + 2, false);
            }
            Assert.AreEqual(5000, pair.Capture().Sequence);
            Assert.False(pair.Acknowledge(1, 60000));
        }
    }
}
