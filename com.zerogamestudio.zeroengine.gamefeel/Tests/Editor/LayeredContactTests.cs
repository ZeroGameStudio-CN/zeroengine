using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class LayeredContactTests
    {
        private static FeedbackAudioSettings Mix => new(1f, 1f, .86f, .9f, 8, 2, 5);

        [TestCase(64)]
        [TestCase(96)]
        [TestCase(480)]
        [TestCase(4096)]
        public void AllProtectedOnsetsSurviveSaturationAndOnlyPlayOnce(int size)
        {
            var gate = new FeedbackOnsetGate(64, .15);
            for (int i = 1; i <= size; ++i)
            {
                var key = new FeedbackKey(i, i + 1);
                Assert.IsTrue(gate.TryBegin(key, 0, out _));
                Assert.IsFalse(gate.TryBegin(key, 0, out _));
            }
            Assert.That(gate.Count, Is.EqualTo(size));
            for (int i = size; i > 0; --i)
                Assert.IsFalse(gate.TryBegin(new FeedbackKey(i, i + 1), .1499, out _));
            Assert.That(gate.TryBegin(new FeedbackKey(1, 2), .15, out _), Is.True);
            Assert.That(gate.Count, Is.EqualTo(1));
        }

        [Test]
        public void FailedOrReusedOutputCannotCancelAnotherReservation()
        {
            var gate = new FeedbackOnsetGate(1, .125);
            var k = new FeedbackKey(1, 1, 1UL << 40);
            Assert.IsTrue(gate.TryBegin(k, 2, out var held));
            Assert.IsTrue(gate.TryBegin(new FeedbackKey(2, 2), 2, out _));
            Assert.IsTrue(gate.Cancel(held));
            Assert.IsTrue(gate.TryBegin(k, 2, out var retry));
            Assert.IsFalse(gate.Cancel(held));
            Assert.IsTrue(gate.TryBegin(k, 1, out _));
            Assert.IsFalse(gate.Cancel(retry));
            Assert.IsFalse(gate.TryBegin(k, 1, out _));
            Assert.IsFalse(gate.TryBegin(k, double.NaN, out _));
            Assert.IsTrue(gate.TryBegin(default, 1, out _));
            Assert.That(gate.Count, Is.EqualTo(1));
            var fixedBudget = new FeedbackGroupGate(1, .25);
            Assert.IsTrue(fixedBudget.Commit(fixedBudget.Evaluate(k, 1, 1), 1));
            Assert.That(fixedBudget.Evaluate(new FeedbackKey(3, 1), 1, 1).Decision,
                Is.EqualTo(FeedbackDecision.CapacityExceeded));
        }

        [Test]
        public void WarmOnsetHistoryDoesNotAllocateAtThePreviousHighWaterMark()
        {
            var gate = new FeedbackOnsetGate(2, .15);
            for (int i = 1; i <= 512; ++i) gate.TryBegin(new FeedbackKey(i, i), 0, out _);
            gate.Reset();
            bool ok = true;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 1; n <= 32; n++)
                for (int i = 1; i <= 512; ++i)
                {
                    var key = new FeedbackKey(i, n);
                    ok &= gate.TryBegin(key, n, out _);
                    ok &= !gate.TryBegin(key, n, out _);
                }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.IsTrue(ok);
            Assert.That(bytes, Is.Zero);
        }

        [Test]
        public void IndependentPulsesCanGrowWithoutRenewingOrEvictingOtherGroups()
        {
            var groups = new FeedbackContactGroups(.025, 2, 8);
            var a = new FeedbackKey(1, 1);
            var b = new FeedbackKey(1, 2);
            var x = new FeedbackKey(1, 1, 20);
            var y = new FeedbackKey(1, 1, 21);
            Assert.That(groups.Observe(a, x, 1), Is.EqualTo(1));
            Assert.That(groups.Observe(b, x, 1), Is.EqualTo(1));
            Assert.That(groups.Observe(a, y, 1), Is.EqualTo(2));
            Assert.That(groups.Observe(new FeedbackKey(3, 3), y, 1), Is.EqualTo(1));
            Assert.That(groups.Observe(a, y, 1.024), Is.EqualTo(2));
            Assert.That(groups.Observe(a, y, 1.025), Is.EqualTo(1));
            Assert.That(groups.Observe(a, x, 1.026), Is.EqualTo(2));
            Assert.That(groups.Observe(a, x, 0), Is.EqualTo(1));
            Assert.That(FeedbackContactGroups.Scale(int.MaxValue, 6, .02f), Is.EqualTo(1.12f).Within(.001));
        }

        [Test]
        public void PositionUsesDistinctExtentsAndKeepsAnUnknownDirectionCentered()
        {
            var beat = new FeedbackAudioBatch(Mix, .025);
            beat.Begin(1, 1);
            beat.Add(new FeedbackKey(1,1),1,1,float.NaN);
            Assert.That(beat.Placement.Main, Is.Zero);
            beat.Add(new FeedbackKey(2,1),1,1,-.8f);
            beat.Add(new FeedbackKey(2,1),1,1,.85f);
            Assert.That(beat.Placement.Width, Is.Zero);
            Assert.That(beat.Placement.Main, Is.LessThan(0));
            beat.Add(new FeedbackKey(3,1),1,1,-.2f);
            Assert.That(beat.Placement.Detail, Is.LessThan(beat.Placement.Main));
            Assert.That(Math.Abs(beat.Placement.Weight), Is.LessThan(Math.Abs(beat.Placement.Main)));
            beat.Add(new FeedbackKey(4,1),1,1,.8f);
            Assert.That(beat.Placement.Main, Is.Zero);
            Assert.That(beat.Placement.Width, Is.EqualTo(.8f).Within(.0001f));
            beat.Reset();
            Assert.That(beat.Placement.Width, Is.Zero);
        }

        [Test]
        public void StereoAccentKeepsMonoFoldDownPeakAndTaper()
        {
            var input = new float[9600];
            for (int i = 0; i < input.Length; i++) input[i] = (float)Math.Sin(i * .023);
            var mono = FeedbackAudioSamples.Accent(input, 48000, 2, .006f, 6200, .0015f, .045f);
            var stereo = FeedbackAudioSamples.StereoTexture(mono, 48000, .55f);
            float side = 0, peak = 0, error = 0;
            for (int i = 0; i < mono.Length; i++)
            {
                float l = stereo[i*2], r = stereo[i*2+1];
                peak = Math.Max(peak, Math.Max(Math.Abs(l), Math.Abs(r)));
                side = Math.Max(side, Math.Abs(l-r));
                error = Math.Max(error, Math.Abs(mono[i] - (l+r) / 2));
            }
            Assert.That(peak, Is.LessThanOrEqualTo(1));
            Assert.That(side, Is.GreaterThan(.01f));
            Assert.That(error, Is.LessThan(1e-6f));
            Assert.That(stereo[0], Is.Zero);
            Assert.That(stereo[stereo.Length-1], Is.Zero);
            Assert.IsNull(FeedbackAudioSamples.Accent(new float[500], 48000, 1, 0, 450, .001f, .05f));
        }

        private sealed class Voice
        {
            internal object Clip;
            internal FeedbackAudioPart Role;
            internal float Pan, Gain;
        }

        private sealed class Output : IFeedbackAudioOutput<object, Voice>
        {
            internal readonly List<Voice> Played = new();
            internal bool Reject;
            internal readonly object Narrow = new(), Wide = new(), Bass = new();
            public bool Available(object clip) => clip != null;
            public bool Playing(Voice v, object c, FeedbackAudioPart p) => v.Clip == c && v.Role == p;
            public void SetPan(Voice v, float p) => v.Pan = p;
            public void ScaleTail(Voice v, float g) => v.Gain *= g;
            public object DefaultAccent(FeedbackAudioPart p, float w) =>
                p == FeedbackAudioPart.Weight ? Bass : w > .12f ? Wide : Narrow;
            public void Observe(object main, int count, bool reused) { }
            public Voice Start(object main, object clip, FeedbackAudioPart role, float pitch, float gain, float pan)
            {
                if (Reject) return null;
                var voice = new Voice { Clip = clip, Role = role, Pan = pan, Gain = gain };
                Played.Add(voice);
                return voice;
            }
        }

        [Test]
        public void SingleSpatialEventUsesAtMostThreeVoicesAndPreservesCooldownAcrossMaterials()
        {
            var sink = new Output();
            var mix = new FeedbackAudioMixer<object, Voice>(sink, Mix, .025, .5f, 1);
            object flesh = new(), metal = new();
            for (int i = 1; i <= 200; i++)
            {
                mix.TryPlay(flesh, new FeedbackKey(i, 1), 3, 1, 1, i%2==0 ? .8f : .2f, true);
                mix.TryPlay(flesh, new FeedbackKey(i, 1), 3, 1, 1, -.8f, true);
            }
            Assert.That(sink.Played.Count, Is.EqualTo(1));
            mix.Flush(3);
            mix.Flush(3);
            Assert.That(sink.Played.Count, Is.EqualTo(3));
            Assert.AreSame(sink.Wide, sink.Played[1].Clip);
            Assert.AreSame(sink.Bass, sink.Played[2].Clip);
            Assert.That(sink.Played[0].Pan, Is.GreaterThan(0));
            Assert.That(sink.Played[1].Pan, Is.GreaterThan(sink.Played[0].Pan));
            Assert.That(sink.Played[2].Pan, Is.InRange(0f,.09f));
            for (int i = 1; i <= 6; i++)
                mix.TryPlay(metal, new FeedbackKey(i, 2), 3, 1, 1, -.5f);
            Assert.IsFalse(mix.TryPlay(new object(), default, 3, 1, 1));
            mix.Flush(3);
            Assert.That(sink.Played.Count, Is.EqualTo(4));
            mix.Reset();
            mix.TryPlay(flesh, default, 4, 1, 1, .6f);
            mix.TryPlay(flesh, default, 4, 1, 1, .6f);
            mix.Flush(4);
            Assert.AreSame(sink.Narrow, sink.Played[5].Clip);
        }

        [Test]
        public void OnlyDistinctContactsEngageFocusAndQuietMixRecovers()
        {
            var focus = new FeedbackAudioFocus(3);
            var sink = new Output();
            var mix = new FeedbackAudioMixer<object, Voice>(sink, Mix, .025) { Focus = focus };
            var clip = new object();
            focus.Protect(1, 1);
            for (int i = 0; i < 30; ++i)
                mix.TryPlay(clip, new FeedbackKey(1, 1), 1, 1, 1, -.8f);
            Assert.IsFalse(focus.Dense(1));
            Assert.That(sink.Played[0].Gain, Is.EqualTo(1));
            Assert.That(focus.SecondaryGain(1), Is.EqualTo(1));
            mix.TryPlay(clip, new FeedbackKey(2, 1), 1, 1, 1, .8f);
            mix.TryPlay(clip, new FeedbackKey(3, 1), 1, 1, 1, .7f);
            mix.Flush(1);
            Assert.That(sink.Played[0].Pan, Is.GreaterThan(.2f));
            Assert.AreSame(sink.Wide, sink.Played[1].Clip);
            Assert.That(focus.SecondaryGain(1), Is.LessThan(.25f));
            Assert.That(focus.ImpactGain(FeedbackAudioPart.Weight, 1),
                Is.GreaterThan(focus.ImpactGain(FeedbackAudioPart.Main, 1)));
            Assert.That(focus.SecondaryGain(1.16), Is.InRange(.25f, .5f));
            Assert.That(focus.SecondaryGain(1.5), Is.EqualTo(1));
            Assert.That(focus.Direction(1.5), Is.Zero);
        }

        [Test]
        public void DenseLayersKeepBothEdgesAndNeverDelayTheNextOnset()
        {
            var sink = new Output();
            var mix = new FeedbackAudioMixer<object, Voice>(sink, Mix, .025) { Focus = new FeedbackAudioFocus(2) };
            object main = new(), foreign = new();
            void Hit(double t, float side, bool both)
            {
                mix.Focus.Protect(t, side);
                for (int i = 0; i < 8; i++)
                    mix.TryPlay(main, new FeedbackKey(1 + i, 2), t, 1, 1, both && i%2==0 ? -.9f : .9f, true);
                mix.TryPlay(foreign, new FeedbackKey(20, 2), t, 1, 1, null, true, foreign, foreign);
                mix.Flush(t);
            }
            Hit(1, -1, true);
            Assert.That(sink.Played.Count, Is.EqualTo(3));
            Assert.That(sink.Played[0].Pan, Is.LessThan(0));
            Assert.AreSame(sink.Wide, sink.Played[1].Clip);
            Assert.That(sink.Played[1].Pan, Is.LessThan(sink.Played[0].Pan));
            Assert.That(sink.Played[2].Pan, Is.InRange(-.1f,0f));
            Hit(1.06, 1, true);
            Assert.That(sink.Played.Count, Is.EqualTo(4));
            Assert.That(sink.Played[3].Pan, Is.GreaterThan(.2f));
            Assert.That(sink.Played[3].Gain, Is.LessThan(.5f));
            Hit(1.21, -1, false);
            Assert.That(sink.Played.Count, Is.EqualTo(7));
            Assert.That(sink.Played[4].Pan, Is.GreaterThan(0));
            Assert.AreSame(sink.Narrow, sink.Played[5].Clip);
            mix.Reset();
            Assert.IsFalse(mix.Focus.Dense(1.21));
        }

        [Test]
        public void FocusExpiresOldAccentsAndRewindsWithoutMutingNewContacts()
        {
            var sink = new Output();
            var mix = new FeedbackAudioMixer<object, Voice>(sink, Mix, .025) { Focus = new FeedbackAudioFocus(2) };
            var clip = new object();
            for (int i=1; i<=8; i++) mix.TryPlay(clip,new FeedbackKey(i,1),2,1,1);
            mix.Flush(2.06);
            Assert.That(sink.Played.Count, Is.EqualTo(1));
            mix.TryPlay(clip,new FeedbackKey(1,1),.2,1,1);
            Assert.That(sink.Played[1].Gain, Is.EqualTo(1));
            Assert.Throws<ArgumentOutOfRangeException>(()=>new FeedbackAudioFocus(1));
            Assert.Throws<ArgumentOutOfRangeException>(()=>new FeedbackAudioFocus(2,double.NaN));
        }

        [Test]
        public void CosmeticWindowRejectsOnlyExactRepeatsAndNeverSlides()
        {
            var w = new FeedbackRepeatWindow<(int,int)>(2,.125);
            Assert.IsFalse(w.Contains((2,1),1));
            Assert.IsFalse(w.Contains((2,1),1)); // failed creation, no Record
            w.Record((2,1),1);
            w.Record((2,1),1.05);
            Assert.IsTrue(w.Contains((2,1),1.06));
            Assert.IsFalse(w.Contains((2,2),1.06));
            w.Record((2,2),1.06);
            Assert.IsFalse(w.Contains((2,1),1.125));
            w.Record((2,1),1.125);
            w.Record((2,3),1.13);
            Assert.IsFalse(w.Contains((2,2),1.13));
            Assert.IsTrue(w.Contains((2,1),1.13));
            Assert.IsFalse(w.Contains((2,1),.4));
            w.Record((1,1),double.NaN);
            Assert.IsFalse(w.Contains((1,1),.4));
            w.Record((1,1),.4);
            w.Reset();
            Assert.IsFalse(w.Contains((1,1),.4));
        }

        [Test]
        public void FailedMainCanRetryAndRapidAttacksOnlyTurnDownTheOwnedTail()
        {
            var sink = new Output { Reject = true };
            var mix = new FeedbackAudioMixer<object, Voice>(sink, Mix, .025,
                rapidIntervalSeconds: .18, rapidGain: .89f, previousGain: .62f);
            var clip = new object();
            var key = new FeedbackKey(1, 1);
            mix.TryPlay(clip,key,1,1,1);
            sink.Reject = false;
            mix.TryPlay(clip,key,1,1,1);
            Assert.That(sink.Played.Count, Is.EqualTo(1));
            mix.TryPlay(clip,key,1.05,1,1);
            Assert.That(sink.Played[0].Gain, Is.EqualTo(.62f));
            Assert.That(sink.Played[1].Gain, Is.EqualTo(.89f));
            sink.Played[1].Role = FeedbackAudioPart.Weight;
            mix.TryPlay(clip,key,1.1,1,1);
            Assert.That(sink.Played[1].Gain, Is.EqualTo(.89f));
            mix.TryPlay(clip,key,.5,1,1);
            Assert.That(sink.Played[3].Gain, Is.EqualTo(1));
        }
    }
}
