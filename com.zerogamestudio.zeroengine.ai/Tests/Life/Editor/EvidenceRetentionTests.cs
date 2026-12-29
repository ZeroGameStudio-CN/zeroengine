using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class EvidenceRetentionTests
    {
        [Test]
        public void CriticalEvidenceDisplacesOnlyWeakContactsAndNeverLosesAHoldAcrossReload()
        {
            var contacts=new SocialHistory(2);
            contacts.EnableEvidenceRetention();
            Assert.AreEqual(SocialResult.Recorded,contacts.Record(new SocialExchange(1,0,1,2,SocialAct.Conversation,30)));
            Assert.AreEqual(SocialResult.Recorded,contacts.Record(new SocialExchange(2,0,1,3,SocialAct.Help,80)));
            Assert.AreEqual(SocialResult.Recorded,contacts.Record(new SocialExchange(3,0,1,4,SocialAct.KeptPromise,60)));
            Assert.AreEqual(1,contacts.RetiredWeak);
            Assert.Zero(contacts.Read(1,2).LastNumber);
            contacts.AdvanceTo(5000);
            contacts.Prune(1,.2);
            Assert.AreEqual(2,contacts.Count);
            var copy=SocialHistory.Restore(contacts.Capture());
            Assert.AreEqual(1,copy.RetiredWeak);
            Assert.AreEqual(2,copy.Read(1,3).LastNumber);
            Assert.AreEqual(SocialResult.AtCapacity,copy.Record(new SocialExchange(4,5000,1,6,SocialAct.Fright,90)));
            Assert.AreEqual(3,copy.LastNumber);
        }

        [Test]
        public void WeakSelectionIsStableAcrossPermutationOfTheSave()
        {
            var contacts=new SocialHistory(2);
            contacts.EnableEvidenceRetention();
            contacts.Record(new SocialExchange(1,0,5,3,SocialAct.Cooperation,32));
            contacts.Record(new SocialExchange(2,0,6,3,SocialAct.Conversation,45));
            var s=contacts.Capture();
            Array.Reverse(s.Bonds);
            var other=SocialHistory.Restore(s);
            foreach(var list in new[]{contacts,other})
            {
                Assert.AreEqual(SocialResult.AtCapacity,list.Record(new SocialExchange(3,0,6,4,SocialAct.Conversation,60)));
                list.AdvanceTo(40);
                Assert.AreEqual(SocialResult.Recorded,list.Record(new SocialExchange(3,40,6,4,SocialAct.Conversation,60)));
            }
            CollectionAssert.AreEqual(contacts.Capture().Bonds,other.Capture().Bonds);
        }

        [Test]
        public void AdviceAloneDoesNotCountAsExperienceAndARepeatDoesNotRerollPersonality()
        {
            var w=IdentityLifecycleTests.Open();
            var initial=w.Find(2);
            var rumor=new SocialExchange(w.LastExchange+1,0,2,4,SocialAct.Rumour,80,EvidenceSource.Told);
            Assert.AreEqual(SocialResult.Recorded,w.Observe(rumor));
            Assert.AreEqual(initial,w.Find(2));
            var help=new SocialExchange(w.LastExchange+1,0,2,4,SocialAct.Help,90);
            Assert.AreEqual(SocialResult.Recorded,w.Observe(help));
            Assert.AreEqual(SocialResult.Replayed,w.Observe(help));
            Assert.AreEqual(initial.Empathy+1,w.Find(2).Empathy);
            w.Observe(new SocialExchange(w.LastExchange+1,0,2,4,SocialAct.Help,90));
            Assert.AreEqual(initial.Empathy+1,w.Find(2).Empathy);
            var x=PopulationArchive.Capture(w).Restore(322);
            Assert.AreEqual(w.Find(2),x.Find(2));
            Assert.True(x.Relation(2,4).Significant);
            Assert.AreEqual(help.Number+1,x.Relation(2,4).LastDirectHelp);
            x.Observe(new SocialExchange(x.LastExchange+1,0,2,4,SocialAct.Help,30,EvidenceSource.Witnessed));
            Assert.AreEqual(help.Number+1,x.Relation(2,4).LastDirectHelp);
            x.Observe(new SocialExchange(x.LastExchange+1,0,2,4,SocialAct.Conversation,20));
            Assert.AreEqual(help.Number+1,x.Relation(2,4).LastDirectHelp);
        }
    }
}
