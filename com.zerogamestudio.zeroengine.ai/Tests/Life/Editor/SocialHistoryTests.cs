using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class SocialHistoryTests
    {
        [Test]
        public void TrustDependsOnRealExperienceAndDirection()
        {
            var social = new SocialHistory(8);
            for (int day = 1; day <= 8; ++day)
            {
                social.AdvanceTo(day);
                Assert.AreEqual(SocialResult.Recorded, social.Record(new SocialExchange(day, day, 81, 10, SocialAct.Help, 95)));
            }
            var before = social.Read(81, 10);
            Assert.True(before.Friend);
            Assert.Greater(before.Trust, .60);
            Assert.Zero(social.Read(10, 81).Trust);
            social.AdvanceTo(9);
            social.Record(new SocialExchange(9, 9, 81, 10, SocialAct.BrokenPromise, 100));
            var hurt = social.Read(81, 10);
            Assert.False(hurt.Friend);
            Assert.True(hurt.Avoids);
            Assert.Less(hurt.Trust, before.Trust);
            social.AdvanceTo(10);
            social.Record(new SocialExchange(10, 10, 81, 10, SocialAct.Reconcile, 100));
            Assert.Less(social.Read(81, 10).Grievance, hurt.Grievance);
            Assert.Less(social.Read(81, 10).Trust, before.Trust);
        }

        [Test]
        public void RumoursCanBeCorrectedButCannotTurnIntoTestimonyOrGrievance()
        {
            var history = new SocialHistory(5);
            var report = new SocialExchange(1, 0, 9, 10, SocialAct.Rumour, 92, EvidenceSource.Told);
            Assert.AreEqual(SocialResult.Recorded, history.Record(report));
            var view = history.Read(9, 10);
            Assert.True(view.HasReasonToCheck);
            Assert.Zero(view.Trust);
            Assert.Zero(view.Grievance);
            Assert.AreEqual(SocialResult.Invalid, history.Record(new SocialExchange(2, 0, 9, 10,
                SocialAct.BrokenPromise, 99, EvidenceSource.Told)));
            Assert.AreEqual(SocialResult.Conflict, history.Record(new SocialExchange(2, 0, 1, 10,
                SocialAct.Correction, 99, reference: 1)));
            Assert.AreEqual(SocialResult.Recorded, history.Record(new SocialExchange(2, 0, 9, 10,
                SocialAct.Correction, 99, reference: 1)));
            Assert.False(history.Read(9, 10).HasReasonToCheck);
            Assert.AreEqual(SocialResult.Stale, history.Record(report));
        }

        [Test]
        public void SameDayRepetitionIsDiscountedAndReceiptsRemainBounded()
        {
            var day = new SocialHistory(1);
            var spaced = new SocialHistory(1);
            for (int n = 1; n <= 14; n++)
            {
                spaced.AdvanceTo(n);
                day.Record(new SocialExchange(n, 0, 1, 2, SocialAct.Conversation, 78));
                spaced.Record(new SocialExchange(n, n, 1, 2, SocialAct.Conversation, 78));
            }
            Assert.Less(day.Read(1, 2).Warmth, spaced.Read(1, 2).Warmth);
            Assert.AreEqual(SocialResult.AtCapacity, spaced.Record(new SocialExchange(15, 14, 1, 3, SocialAct.Help, 90)));
            Assert.AreEqual(SocialResult.Replayed, spaced.Record(new SocialExchange(14, 14, 1, 2, SocialAct.Conversation, 78)));
            Assert.AreEqual(SocialResult.Conflict, spaced.Record(new SocialExchange(14, 14, 1, 2, SocialAct.Help, 90)));
            spaced.AdvanceTo(2200);
            Assert.AreEqual(1, spaced.Prune(500, .10));
            var clean = SocialHistory.Restore(spaced.Capture());
            Assert.Zero(clean.Count);
            Assert.AreEqual(14, clean.LastNumber);
            Assert.AreEqual(SocialResult.Recorded, clean.Record(new SocialExchange(15, 2200, 1, 3, SocialAct.Help, 90)));
        }

        [Test]
        public void FearFadesBeforeTrustAndSamplingMoreOftenCannotAlterHistory()
        {
            var social = new SocialHistory(3);
            social.Record(new SocialExchange(1, 0, 1, 2, SocialAct.KeptPromise, 98));
            social.AdvanceTo(1);
            social.Record(new SocialExchange(2, 1, 1, 2, SocialAct.Fright, 90));
            var before = social.Read(1, 2);
            var second = SocialHistory.Restore(social.Capture());
            for (int day = 2; day <= 10; ++day)
            {
                social.AdvanceTo(day);
                _ = social.Read(1, 2);
            }
            second.AdvanceTo(10);
            var after = second.Read(1, 2);
            Assert.AreEqual(before.Fear / 2, after.Fear, 1e-8);
            Assert.Greater(after.Trust, before.Trust * .95);
            Assert.AreEqual(after, social.Read(1, 2));
            var corrupt = social.Capture();
            corrupt.Bonds[0].Trust = double.NaN;
            Assert.Throws<ArgumentException>(() => SocialHistory.Restore(corrupt));
            Assert.AreEqual(after, social.Read(1, 2));
        }
    }
}
