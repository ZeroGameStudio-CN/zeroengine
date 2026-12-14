using System;
using NUnit.Framework;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class SecondaryFeedbackTests
    {
        [Test]
        public void SameSoundMergesAcrossCallSitesWithoutRenewalOrInterferingWithOtherSounds()
        {
            var channel = new FeedbackSecondaryChannel(new FeedbackAudioFocus(), .125, 1);
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,
                channel.TryBegin(1,1,.8f,1.15f,-.56f,out var first));
            Assert.That(first.Gain,Is.EqualTo(.8f));
            Assert.That(first.Pitch,Is.EqualTo(1.15f));
            Assert.That(first.Pan,Is.EqualTo(-.56f));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Merged,channel.TryBegin(1,1.1,1,1,1,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,channel.TryBegin(1UL<<40,1.11,1,1,null,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,channel.TryBegin(1,1.125,1,1,1,out var second));
            Assert.IsFalse(channel.Cancel(first));
            Assert.IsTrue(channel.Cancel(second));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,channel.TryBegin(1,1.125,1,1,1,out _));
        }

        [Test]
        public void SilentInvalidOrFailedOutputDoesNotSpendTheIdentity()
        {
            var c = new FeedbackSecondaryChannel(new FeedbackAudioFocus(),.23);
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Invalid,c.TryBegin(0,2,1,1,0,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Invalid,c.TryBegin(8,2,0,1,0,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Invalid,c.TryBegin(8,2,1,float.NaN,0,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Invalid,c.TryBegin(8,double.PositiveInfinity,1,1,0,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,c.TryBegin(8,2,3,9,float.NaN,out var s));
            Assert.That(s.Gain,Is.EqualTo(1));
            Assert.That(s.Pitch,Is.EqualTo(3));
            Assert.That(s.Pan,Is.Zero);
            Assert.IsTrue(c.Cancel(s));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,c.TryBegin(8,2,1,1,2,out var next));
            Assert.That(next.Pan,Is.EqualTo(1));
            c.Reset();
            Assert.IsFalse(c.Cancel(next));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,c.TryBegin(8,2,1,1,0,out _));
            Assert.AreEqual(FeedbackSecondaryChannel.Decision.Start,c.TryBegin(8,1,1,1,0,out _));
        }

        [Test]
        public void DenseSecondaryOnsetsYieldToProtectedCueWithoutRetuningPitchOrPan()
        {
            var focus = new FeedbackAudioFocus(2);
            var c = new FeedbackSecondaryChannel(focus,.2);
            focus.Observe(2);
            focus.Observe(2);
            focus.Protect(2,1);
            c.TryBegin(1,2,.9f,1.1f,-.4f,out var start);
            Assert.That(start.Gain,Is.InRange(.1f,.2f));
            Assert.That(start.Pitch,Is.EqualTo(1.1f));
            Assert.That(start.Pan,Is.EqualTo(-.4f));
            c.TryBegin(1,3,.9f,1.1f,-.4f,out var end);
            Assert.That(end.Gain,Is.EqualTo(.9f));
        }

        [Test]
        public void HysteresisRetainsActualSourceTargetStyleAndBeatInputs()
        {
            var d = new FeedbackNumberDensity(10,6,.43f,.09f);
            var original = new FeedbackNumberContext(FeedbackNumberMode.AdaptiveStream,42,91,7,false,33);
            float duration=.08f, refresh=.02f;
            d.Observe(9);
            Assert.AreEqual(original,d.Resolve(original,ref duration,ref refresh));
            d.Observe(10);
            d.Observe(7);
            var result = d.Resolve(original,ref duration,ref refresh);
            Assert.AreEqual(new FeedbackNumberContext(FeedbackNumberMode.Accumulate,42,91,7,false,33), result);
            Assert.AreEqual(.43f,duration);
            Assert.AreEqual(.09f,refresh);
            d.Observe(6);
            Assert.IsFalse(d.Dense);
            d.Observe(300);
            d.Observe(300,false);
            Assert.IsFalse(d.Dense);
        }

        [Test]
        public void NeverReclassifySpecialOrAnonymousNumbers()
        {
            var d = new FeedbackNumberDensity(64,24,.4f,.1f);
            d.Observe(550);
            foreach (var context in new[] {
                new FeedbackNumberContext(FeedbackNumberMode.Action,1,2,3),
                new FeedbackNumberContext(FeedbackNumberMode.Individual,1,2,3),
                new FeedbackNumberContext(FeedbackNumberMode.AdaptiveStream,1,2,3,true),
                new FeedbackNumberContext(FeedbackNumberMode.AdaptiveStream,1,0,3),
                new FeedbackNumberContext(FeedbackNumberMode.AdaptiveStream,1,2,0) })
            {
                float duration=.07f, refresh=.03f;
                Assert.AreEqual(context, d.Resolve(context,ref duration,ref refresh));
                Assert.AreEqual(.07f,duration);
                Assert.AreEqual(.03f,refresh);
            }
            Assert.Throws<ArgumentOutOfRangeException>(()=>new FeedbackNumberDensity(3,3,.1f,.1f));
            Assert.Throws<ArgumentOutOfRangeException>(()=>new FeedbackNumberDensity(4,3,.1f,.2f));
        }
    }
}
