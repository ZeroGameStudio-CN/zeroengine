using NUnit.Framework;
using UnityEngine;

namespace ZeroEngine.Render.Tests.Editor
{
    public sealed class StatusVisualTrackTests
    {
        private static StatusVisualTrack Create() => new(new VisualPulseTiming(.08f, .4f, .6f, 1.3f),
            new VisualPulseTiming(0f, .1f, .2f, .55f));

        [Test]
        public void RetargetAndPausePreserveThePulseUntilARealRetrigger()
        {
            var track = Create();
            track.Emphasize();
            track.Advance(.45f, 1f, .3f);
            Assert.That(track.Accent.y, Is.EqualTo(1f));
            var seed = track.Variation;
            var sample = track.Accent;
            track.Advance(0f, .5f, .3f);
            Assert.That(track.Accent, Is.EqualTo(sample));
            track.Advance(.02f, .5f, .3f);
            Assert.That(track.Accent.x, Is.GreaterThan(sample.x));
            track.Emphasize();
            Assert.That(track.Accent, Is.EqualTo(Vector2.zero));
            Assert.That(track.Variation, Is.Not.EqualTo(seed));
        }

        [Test]
        public void ReliefOrRemovalCancelsTheAccentAndDoesNotReviveItOnReentry()
        {
            var track = Create();
            track.Emphasize();
            track.Advance(.4f, 1f, .3f);
            track.Relieve();
            track.Advance(.12f, .5f, .3f);
            Assert.That(track.Accent, Is.EqualTo(Vector2.zero));
            Assert.That(track.Relief.y, Is.EqualTo(1f));
            track.Emphasize();
            track.Advance(.4f, 0f, .2f);
            track.Advance(.12f, 1f, .2f);
            Assert.That(track.Accent, Is.EqualTo(Vector2.zero));
            Assert.That(track.Relief, Is.EqualTo(Vector2.zero));
            Assert.That(StatusVisualTrack.Normalize(1, 3), Is.EqualTo(1f / 3f));
            Assert.That(StatusVisualTrack.Normalize(4, 3), Is.EqualTo(1f));
            Assert.That(StatusVisualTrack.Normalize(1, 0), Is.Zero);
        }
    }
}
