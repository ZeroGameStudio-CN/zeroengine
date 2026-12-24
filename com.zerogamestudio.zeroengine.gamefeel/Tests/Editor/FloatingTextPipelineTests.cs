using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.GameFeel;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class FloatingTextPipelineTests
    {
        private sealed class Target { public int Life = 1; }

        private struct Spec { public float X, Y, W, H; }

        /// <summary>Deterministic backend: displays are Ready immediately, expire after Lifetime seconds.</summary>
        private sealed class FakeSink : IFloatingTextSink<Spec>
        {
            internal sealed class Slot
            {
                public uint Generation; public bool Used, Retired, Pending;
                public Spec Spec; public FloatingTextSpawnHint Hint; public double Value; public int Pulses, Updates;
                public double Age; public FloatingTextPlacement Placement;
            }
            public readonly List<Slot> Slots = new();
            public double Lifetime = 1.2;
            public int Created, Released;
            public bool CreatePending;

            public bool TryCreate(in Spec spec, double value, in FloatingTextSpawnHint hint, out FloatingTextHandle handle)
            {
                int index = Slots.FindIndex(s => !s.Used);
                if (index < 0) { Slots.Add(new Slot()); index = Slots.Count - 1; }
                var slot = Slots[index];
                slot.Used = true; slot.Retired = false; slot.Pending = CreatePending; slot.Generation++;
                slot.Spec = spec; slot.Hint = hint; slot.Value = value; slot.Pulses = slot.Updates = 0; slot.Age = 0;
                handle = new FloatingTextHandle(index, slot.Generation);
                Created++;
                return true;
            }

            private Slot Get(FloatingTextHandle h) =>
                h.Index >= 0 && h.Index < Slots.Count && Slots[h.Index].Used && Slots[h.Index].Generation == h.Generation
                    ? Slots[h.Index] : null;

            public FloatingTextApplyResult TryUpdateNumber(FloatingTextHandle handle, double total, bool pulse)
            {
                var slot = Get(handle);
                if (slot == null || slot.Age >= Lifetime) return FloatingTextApplyResult.Expired;
                slot.Value = total; slot.Updates++; if (pulse) slot.Pulses++;
                return FloatingTextApplyResult.Applied;
            }

            public FloatingTextSampleState TrySample(FloatingTextHandle handle, out FloatingTextSample sample)
            {
                sample = default;
                var slot = Get(handle);
                if (slot == null || slot.Age >= Lifetime) return FloatingTextSampleState.Expired;
                if (slot.Pending) return FloatingTextSampleState.Pending;
                var s = slot.Spec;
                sample.Bounds = new FloatingTextRect(s.X - s.W * .5f, s.Y, s.X + s.W * .5f, s.Y + s.H);
                sample.Leaving = slot.Retired;
                return FloatingTextSampleState.Ready;
            }

            public void ApplyPlacement(FloatingTextHandle handle, in FloatingTextPlacement placement)
            { var slot = Get(handle); if (slot != null) slot.Placement = placement; }

            public void Retire(FloatingTextHandle handle) { var slot = Get(handle); if (slot != null) slot.Retired = true; }

            public void Release(FloatingTextHandle handle)
            { var slot = Get(handle); if (slot == null) return; slot.Used = false; Released++; }

            public void Advance(double dt) { foreach (var s in Slots) if (s.Used) s.Age += dt; }
            public Slot this[FloatingTextHandle h] => Get(h);
        }

        private static readonly FloatingTextScreen Screen = new(new FloatingTextRect(0f, 0f, 1920f, 1080f));
        private static readonly FeedbackNumberContext Accumulate = new(FeedbackNumberMode.Accumulate, 1, 1, 1);
        private static readonly Spec Center = new() { X = 900f, Y = 500f, W = 200f, H = 40f };

        private static FloatingTextPipeline<Target, int, int, Spec> Create(FakeSink sink,
            FloatingTextLayoutSettings settings = null) =>
            new(sink, settings ?? new FloatingTextLayoutSettings(), t => t.Life, (t, life) => t.Life == life, 32);

        [Test]
        public void MergesIntoOneDisplayAndFlushesFinalTotalByDeadline()
        {
            var sink = new FakeSink();
            var pipeline = Create(sink);
            var target = new Target();
            var key = new FloatingTextLayoutKey(1);
            var first = pipeline.SubmitNumber(target, 0, Accumulate, 10, 0d, .4, .1, false, Center, key);
            var second = pipeline.SubmitNumber(target, 0, Accumulate, 5, .02, .4, .1, false, Center, key);
            var third = pipeline.SubmitNumber(target, 0, Accumulate, 7, .04, .4, .1, false, Center, key);

            Assert.That(sink.Created, Is.EqualTo(1));
            Assert.That(second, Is.EqualTo(first));
            Assert.That(third, Is.EqualTo(first));
            pipeline.Tick(.05, .05, Screen);
            Assert.That(sink[first].Value, Is.EqualTo(10), "intermediate totals respect the refresh cadence");
            pipeline.Tick(.11, .11, Screen);
            Assert.That(sink[first].Value, Is.EqualTo(22));
            Assert.That(sink[first].Pulses, Is.EqualTo(1));
        }

        [Test]
        public void FinalTotalIsNeverLostToCadence()
        {
            var sink = new FakeSink();
            var pipeline = Create(sink);
            var target = new Target();
            var key = new FloatingTextLayoutKey(1);
            var h = pipeline.SubmitNumber(target, 0, Accumulate, 1, 0d, .3, 10d, false, Center, key);
            pipeline.SubmitNumber(target, 0, Accumulate, 2, .1, .3, 10d, false, Center, key);
            pipeline.Tick(.2, .2, Screen);
            Assert.That(sink[h].Value, Is.EqualTo(1));
            pipeline.Tick(.31, .31, Screen);
            Assert.That(sink[h].Value, Is.EqualTo(3));
        }

        [Test]
        public void ExpiredDisplaysAreReleasedAndNewHitsCreateNewDisplays()
        {
            var sink = new FakeSink { Lifetime = .5 };
            var pipeline = Create(sink);
            var target = new Target();
            var key = new FloatingTextLayoutKey(1);
            var context = new FeedbackNumberContext(FeedbackNumberMode.Accumulate, 1, 1, 2);
            var h = pipeline.SubmitNumber(target, 0, context, 1, 0d, .6, 0d, false, Center, key);
            sink.Advance(.55);
            pipeline.Tick(.55, .55, Screen);
            Assert.That(sink.Released, Is.EqualTo(1));
            Assert.That(pipeline.ActiveCount, Is.Zero);
            var next = pipeline.SubmitNumber(target, 0, context, 1, .56, .6, 0d, false, Center, key);
            Assert.That(next, Is.Not.EqualTo(h));
            Assert.That(sink.Created, Is.EqualTo(2));
        }

        [Test]
        public void AccumulatingDisplayIsProtectedUntilItsWindowCloses()
        {
            var sink = new FakeSink();
            var settings = new FloatingTextLayoutSettings { MaxPerGroup = 1, MinReadableSeconds = 0f };
            var pipeline = Create(sink, settings);
            var target = new Target();
            var key = new FloatingTextLayoutKey(1);
            var individual = new FeedbackNumberContext(FeedbackNumberMode.Individual, 1, 1, 1);
            var a = pipeline.SubmitNumber(target, 0, Accumulate, 1, 0d, .3, 0d, false, Center, key);
            pipeline.SubmitNumber(target, 1, individual, 1, .01, .3, 0d, false, Center, key);
            pipeline.Tick(.02, .02, Screen);
            Assert.That(sink[a].Retired, Is.False, "an open accumulation window keeps its display");
            pipeline.Tick(.31, .31, Screen);
            Assert.That(sink[a].Retired, Is.True, "the older display then yields its readable slot");
            var c = pipeline.SubmitNumber(target, 0, Accumulate, 4, .32, .3, 0d, false, Center, key);
            Assert.That(c, Is.Not.EqualTo(a));
        }

        [Test]
        public void TextAndNumbersShareTheGroupLayout()
        {
            var sink = new FakeSink();
            var pipeline = Create(sink, new FloatingTextLayoutSettings { Mode = FloatingTextLayoutMode.VerticalStack });
            var target = new Target();
            var key = new FloatingTextLayoutKey(9);
            var number = pipeline.SubmitNumber(target, 0, Accumulate, 1, 0d, .2, 0d, false, Center, key);
            var text = pipeline.SubmitText(Center, key, .01);
            pipeline.Tick(.02, .02, Screen);
            Assert.That(sink[text].Placement.OffsetY, Is.Zero, "newest stays");
            Assert.That(sink[number].Placement.OffsetY, Is.GreaterThanOrEqualTo(40f));
        }

        [Test]
        public void PerGroupAlternationIsIndependentOfOtherTargetsAndCrits()
        {
            var sink = new FakeSink();
            var pipeline = Create(sink);
            var a = new Target(); var b = new Target();
            var ind = new FeedbackNumberContext(FeedbackNumberMode.Individual, 1, 1, 1);
            var a1 = pipeline.SubmitNumber(a, 0, ind, 10, 0d, .1, 0d, false, Center, new FloatingTextLayoutKey(1));
            var b1 = pipeline.SubmitNumber(b, 0, ind, 10, .01, .1, 0d, false, Center, new FloatingTextLayoutKey(2));
            var aCrit = pipeline.SubmitNumber(a, 1, ind, 99, .02, .1, 0d, false, Center, new FloatingTextLayoutKey(1, priority: 2, isProtected: true));
            var a2 = pipeline.SubmitNumber(a, 0, ind, 10, .03, .1, 0d, false, Center, new FloatingTextLayoutKey(1));
            var b2 = pipeline.SubmitNumber(b, 0, ind, 10, .04, .1, 0d, false, Center, new FloatingTextLayoutKey(2));
            var forced = pipeline.SubmitNumber(a, 0, ind, 10, .05, .1, 0d, false, Center, new FloatingTextLayoutKey(1, direction: -1));

            Assert.That(sink[a1].Hint.SideSign, Is.EqualTo(1));
            Assert.That(sink[a2].Hint.SideSign, Is.EqualTo(-1), "target A must alternate even with B hits and a crit in between");
            Assert.That(sink[b1].Hint.SideSign, Is.EqualTo(1));
            Assert.That(sink[b2].Hint.SideSign, Is.EqualTo(-1), "target B alternates independently");
            Assert.That(sink[aCrit].Hint.SideSign, Is.EqualTo(1));
            Assert.That(sink[forced].Hint.SideSign, Is.EqualTo(-1), "explicit attack direction overrides alternation");
        }

        [Test]
        public void HeroFocusSelectionCrowdDensityAndDirectionalThreeToOneFanWorkDeterministically()
        {
            var sink = new FakeSink { Lifetime = 2.0 };
            var settings = new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Scatter, ScatterAssist = true,
                CrowdStart = 30, CrowdFull = 60, FocusHoldSeconds = .22f, MaxPerGroup = 12
            };
            var pipeline = Create(sink, settings);
            var target = new Target();
            var ind = new FeedbackNumberContext(FeedbackNumberMode.Individual, 1, 1, 1);

            var c1 = pipeline.SubmitNumber(target, 1, ind, 5000, 0d, 0d, 0d, false, Center, new FloatingTextLayoutKey(1, priority: 2, isProtected: true, direction: 1));
            var c2 = pipeline.SubmitNumber(target, 1, ind, 5200, .05, 0d, 0d, false, Center, new FloatingTextLayoutKey(1, priority: 2, isProtected: true, direction: 1));
            var cBig = pipeline.SubmitNumber(target, 1, ind, 9000, .08, 0d, 0d, false, Center, new FloatingTextLayoutKey(1, priority: 2, isProtected: true, direction: 1));
            var cAfterHold = pipeline.SubmitNumber(target, 1, ind, 4000, .35, 0d, 0d, false, Center, new FloatingTextLayoutKey(1, priority: 2, isProtected: true, direction: 1));

            Assert.That(sink[c1].Hint.IsFocus, Is.True, "first crit claims hero focus");
            Assert.That(sink[c2].Hint.IsFocus, Is.False, "similar-value crit within 220ms stays background");
            Assert.That(sink[cBig].Hint.IsFocus, Is.True, "significantly larger crit (>=1.35x) promotes to hero focus");
            Assert.That(sink[cAfterHold].Hint.IsFocus, Is.True, "after 220ms hold window a new hero focus can emerge");
            Assert.That(sink[c1].Hint.Crowd01, Is.Zero);

            // 3:1 directional knockback fan on ordinary hits.
            var sides = new int[4];
            for (int i = 0; i < 4; i++)
            {
                var h = pipeline.SubmitNumber(target, 0, ind, 100, .40 + i * .01, 0d, 0d, false, Center, new FloatingTextLayoutKey(2, direction: 1));
                sides[i] = sink[h].Hint.SideSign;
            }
            Assert.That(sides, Is.EqualTo(new[] { 1, 1, 1, -1 }));

            // Flood 45 visible damage displays across groups -> smoothstep Crowd01 at u=0.5 is exactly 0.5.
            pipeline.Clear();
            for (int i = 0; i < 45; i++)
                pipeline.SubmitNumber(target, 0, ind, 100, .01 * i, 0d, 0d, false, Center, new FloatingTextLayoutKey((ulong)(i % 5 + 1)));
            var probe = pipeline.SubmitNumber(target, 1, ind, 5000, .50, 0d, 0d, false, Center, new FloatingTextLayoutKey(99, priority: 2));
            Assert.That(sink[probe].Hint.VisibleDamageCount, Is.EqualTo(45));
            Assert.That(sink[probe].Hint.Crowd01, Is.EqualTo(.5f).Within(1e-4f));

            // Crowd crown discipline: hold window stretches toward FocusHoldCrowdSeconds (0.52s),
            // small escalations stay background, and a true jackpot supersedes and retires the previous crown.
            var mid = pipeline.SubmitNumber(target, 1, ind, 8000, .60, 0d, 0d, false, Center, new FloatingTextLayoutKey(99, priority: 2));
            Assert.That(sink[mid].Hint.IsFocus, Is.False, "1.6x crit during crowd hold stays compact background");
            Assert.That(sink[probe].Retired, Is.False);
            var jackpot = pipeline.SubmitNumber(target, 1, ind, 15000, .65, 0d, 0d, false, Center, new FloatingTextLayoutKey(99, priority: 2));
            Assert.That(sink[jackpot].Hint.IsFocus, Is.True, "true jackpot (>=2.5x) takes over crown");
            Assert.That(sink[probe].Retired, Is.True, "superseded crowd crown retires smoothly so each target keeps 1 crown");
            Assert.That(sink[jackpot].Retired, Is.False);
        }

        [Test]
        public void PendingDisplaysAreSkippedUntilReady()
        {
            var sink = new FakeSink { CreatePending = true };
            var pipeline = Create(sink);
            var h = pipeline.SubmitText(Center, new FloatingTextLayoutKey(1), 0d);
            pipeline.Tick(.01, .01, Screen);
            Assert.That(sink[h].Placement.LayoutVersion, Is.Zero);
            sink[h].Pending = false;
            pipeline.Tick(.02, .02, Screen);
            Assert.That(sink[h].Placement.LayoutVersion, Is.Not.Zero);
        }

        [Test]
        public void TargetLifetimeChangeDetachesMergeWindows()
        {
            var sink = new FakeSink();
            var pipeline = Create(sink);
            var target = new Target();
            var key = new FloatingTextLayoutKey(1);
            var a = pipeline.SubmitNumber(target, 0, Accumulate, 1, 0d, .4, 0d, false, Center, key);
            target.Life++;
            var b = pipeline.SubmitNumber(target, 0, Accumulate, 1, .01, .4, 0d, false, Center, key);
            Assert.That(b, Is.Not.EqualTo(a));
        }

        [Test]
        public void ClearReleasesEverythingAndSteadyStateDoesNotAllocate()
        {
            var sink = new FakeSink { Lifetime = 100 };
            var pipeline = Create(sink);
            var target = new Target();
            for (int i = 0; i < 16; i++)
                pipeline.SubmitText(new Spec { X = 100f * i, Y = 300f, W = 80f, H = 30f }, new FloatingTextLayoutKey((ulong)(i % 4 + 1)), 0d);
            pipeline.Tick(.01, .01, Screen);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int frame = 0; frame < 10; frame++) pipeline.Tick(.02 + frame * .016, .02 + frame * .016, Screen);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
            pipeline.Clear();
            Assert.That(pipeline.ActiveCount, Is.Zero);
            Assert.That(sink.Released, Is.EqualTo(16));
        }
    }
}
