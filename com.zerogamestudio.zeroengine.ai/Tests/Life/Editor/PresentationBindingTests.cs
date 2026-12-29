using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class PresentationBindingTests
    {
        [Test]
        public void ExactNumbersAreNeverFloatIdsAndFixedBindingsHaveNoSeed()
        {
            Assert.AreEqual("9007199254741001",new ViewPerson("world.river",9007199254741001).personId);
            Assert.AreEqual("9223372036854775807",new ViewPerson("world.river",long.MaxValue).personId);
            var w=IdentityLifecycleTests.Open();
            var msg=new PresentationSession(w,"stage.a").Bind(1).Read(new ViewAction("listen"));
            Assert.IsTrue(msg.IsValid());
            Assert.IsNull(msg.identity.appearanceSeed);
            Assert.AreEqual("story.one",msg.identity.authoredCharacter);
            Assert.IsNull(msg.life.ageYears);
            Assert.IsEmpty(msg.life.culturalContexts);
            msg.identity.appearanceSeed="0000000000000000";
            Assert.IsFalse(msg.IsValid());
            msg.identity.appearanceSeed=null;
            msg.person.personId="01";
            Assert.IsFalse(msg.IsValid());
            msg.person.personId="9223372036854775808";
            Assert.IsFalse(msg.IsValid());
        }

        [Test]
        public void NewerFullStateMaySkipButLateArtCannotReplaceAReboundPerson()
        {
            var w=IdentityLifecycleTests.Open();
            var session=new PresentationSession(w,"street.a");
            var a=session.Bind(2);
            var receiver=new PresentationReader(a.Person,a.Lease);
            var first=a.Read(new ViewAction("walk","walking"));
            Assert.AreEqual(ViewRead.Accepted,receiver.Read(first));
            var retry=a.Read(new ViewAction("walk","walking"));
            Assert.AreEqual(ViewRead.Replay,receiver.Read(retry));
            first.life.occupations.status="retired";
            Assert.AreEqual(ViewRead.Invalid,receiver.Read(first));
            first.life=retry.life;
            first.action.activity="sit";
            Assert.AreEqual(ViewRead.Conflict,receiver.Read(first));
            var middle=a.Read(new ViewAction("visit"));
            var final=a.Read(new ViewAction("sit","seated"));
            Assert.AreEqual(ViewRead.Accepted,receiver.Read(final));
            Assert.AreEqual(ViewRead.Stale,receiver.Read(middle));
            Assert.IsFalse(receiver.IsCurrent(middle.person,middle.binding));
            Assert.IsTrue(a.Observe(ViewFeedback.For(final,"degraded","missing.pose")));
            var release=a.Release("rebind");
            Assert.AreEqual(ViewRead.Accepted,receiver.Read(release));
            Assert.AreEqual(ViewRead.Replay,receiver.Read(release));
            Assert.AreEqual(ViewRead.Closed,receiver.Read(final));
            Assert.False(a.Observe(ViewFeedback.For(final,"presented")));
            Assert.True(a.Observe(ViewFeedback.For(release,"released")));
            var b=session.Bind(3);
            Assert.AreNotEqual(a.Lease,b.Lease);
            var now=b.Read(new ViewAction("sit","seated"));
            Assert.False(b.Observe(ViewFeedback.For(final,"presented")));
            Assert.False(receiver.IsCurrent(now.person,now.binding));
            var again=new PresentationSession(PopulationArchive.Capture(w).Restore(322),"street.b").Bind(2);
            var back=again.Read(new ViewAction("walk","walking"));
            Assert.AreEqual(1,back.binding.sequence);
            Assert.AreEqual(final.identity.appearanceSeed,back.identity.appearanceSeed);
            Assert.False(again.Observe(ViewFeedback.For(retry,"unavailable","gone")));
        }

        [Test]
        public void SemanticInputsAreDetachedAndCannotIssueAnUnqualifiedShiftOrAnExtraHand()
        {
            var w=IdentityLifecycleTests.Open();
            var a=new PresentationSession(w,"stage.a").Bind(2);
            var job=w.Person(2).Primary;
            var held=new[]{new ViewGrip("both","goods.parcel","loaded")};
            var action=new ViewAction("carry.freight","walking",job,held,new[]{"weather.rain"});
            var snapshot=a.Read(action,"secure",true,true);
            held[0].state="lost";
            Assert.AreEqual("loaded",snapshot.action.hands[0].state);
            Assert.AreEqual("secure",snapshot.life.resourceBand);
            Assert.IsNotNull(snapshot.life.ageYears);
            action.hands=new[]{held[0],new ViewGrip("right","tool.rain_shield","open")};
            Assert.Throws<ArgumentException>(()=>a.Read(action));
            action.hands=held;
            action.workingAs="job.no_such_contract";
            Assert.Throws<ArgumentException>(()=>a.Read(action));
            action.workingAs=null;
            held[0].function="atlas.a17";
            Assert.Throws<ArgumentException>(()=>a.Read(action));
            Assert.AreEqual(1,a.Sequence);
            Assert.AreEqual(job,w.Person(2).Primary);
            Assert.Zero(w.LastWorkReceipt);
        }

        [Test]
        public void AChangedSeedIsRefusedEvenWithAHigherSequenceAndNoFeedbackChangesFacts()
        {
            var w=IdentityLifecycleTests.Open();
            var a=new PresentationSession(w,"stage.z").Bind(2);
            var before=w.Find(2);
            var r=new PresentationReader(a.Person,a.Lease);
            var first=a.Read(new ViewAction("arrive"));
            Assert.AreEqual(ViewRead.Accepted,r.Read(first));
            var next=a.Read(new ViewAction("wait"));
            next.identity.appearanceSeed="abcd1234abcd1234";
            Assert.AreEqual(ViewRead.Conflict,r.Read(next));
            next.version="1.0";
            Assert.AreEqual(ViewRead.Incompatible,r.Read(next));
            Assert.IsTrue(r.IsCurrent(first.person,first.binding));
            var actual=a.Read(new ViewAction("wait"));
            Assert.True(a.Observe(ViewFeedback.For(actual,"unavailable","missing.character")));
            Assert.AreEqual(before,w.Find(2));
            Assert.AreEqual(first.identity.appearanceSeed,w.Person(2).AppearanceSeed);
        }
    }
}
