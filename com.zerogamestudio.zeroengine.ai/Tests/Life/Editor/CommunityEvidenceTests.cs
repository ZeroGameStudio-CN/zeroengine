using System;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class CommunityEvidenceTests
    {
        private static PopulationDirector Family(CivicRules cfg)
        {
            var r=PopulationRules.Default;
            var people=new[] {
                new LifeRecord { Id=3, Household=2, District=1, Guardian=2, AgeDays=14*360,
                    Permissions=LifePermissions.Ordinary },
                new LifeRecord { Id=2, Household=2, District=1, AgeDays=47*360,
                    Permissions=LifePermissions.Ordinary, Skill=36 },
                new LifeRecord { Id=1, Household=1, District=1, AgeDays=54*360, Skill=90,
                    Permissions=LifePermissions.Ordinary, StoryProtected=true }
            };
            return PopulationDirector.CreateCommunity(1,"world.family",124,r,people,new[] {
                new DistrictSupply {Id=1,Beds=4,Jobs=3,Meals=10,Water=16,CareSlots=1}
            }, Array.Empty<TravelCorridor>(),cfg,Array.Empty<ArrivalWindow>());
        }

        [Test]
        public void OneKnownParentNeverInventsAnotherOrConflatesCustodyAndAdoption()
        {
            var rules=IdentityLifecycleTests.Config();
            rules.AgeVariationYears=0;
            rules.Family=new[] {new FamilyEvidence {Child=3,Adult=1,Fact=FamilyFact.KnownParent,Record="register.a"}};
            var w=Family(rules);
            Assert.AreEqual(2,w.Find(3).Guardian);
            Assert.Zero(w.Find(3).ParentA);
            Assert.AreEqual(1,w.DocumentsFor(3).Single().Adult);
            rules.Family[0].Adult=2;
            rules.Family[0].Fact=FamilyFact.AdoptiveParent;
            var adopted=Family(rules);
            Assert.Zero(adopted.Find(3).ParentB);
            var restored=PopulationArchive.Capture(adopted).Restore(1);
            Assert.AreEqual(FamilyFact.AdoptiveParent,restored.DocumentsFor(3).Single().Fact);
            Assert.AreEqual(FamilyFact.KnownParent,w.DocumentsFor(3).Single().Fact);
            rules.Family=new[]{rules.Family[0],new FamilyEvidence{Child=2,Adult=3,Record="fake"}};
            Assert.Throws<ArgumentException>(()=>Family(rules));
        }

        [Test]
        public void OnlyRealTrainingCanCreateAMentorAndItCannotPayWages()
        {
            var w=Family(IdentityLifecycleTests.Config());
            var lesson=new LessonProof{Number=1,Day=0,Teacher=1,Student=3,Skill="skill.read",Minutes=60};
            var before=w.Find(3);
            Assert.AreEqual(WorkStatus.Applied,w.ConfirmLesson(lesson));
            Assert.AreEqual(WorkStatus.Replay,w.ConfirmLesson(lesson));
            Assert.AreEqual(before,w.Find(3));
            var read=w.Person(3).Skills.Single(x=>x.Skill=="skill.read");
            Assert.AreEqual(1,read.Mentor);
            Assert.AreEqual(60,read.StudyMinutes);
            Assert.Zero(read.WorkMinutes);
            Assert.Zero(w.LastWorkReceipt);
            var copy=PopulationArchive.Capture(w).Restore(1);
            Assert.AreEqual(WorkStatus.Replay,copy.ConfirmLesson(lesson));
            lesson.Number++;
            Assert.AreEqual(WorkStatus.Invalid,copy.ConfirmLesson(lesson));
            copy.AdvanceTo(1,1);lesson.Day++;
            lesson.Student=1;lesson.Teacher=3;
            Assert.AreEqual(WorkStatus.Invalid,copy.ConfirmLesson(lesson));
        }

        [Test]
        public void CheckedRestoreComparesTrustedAuthorDataEvenIfArchiveAndRulesAgreeWithEachOther()
        {
            var cfg=IdentityLifecycleTests.Config();
            var w=IdentityLifecycleTests.Open(policy:cfg);
            var roster=w.Capture().People;
            var copy=PopulationArchive.Capture(w);
            Assert.AreEqual(w.Person(1).FullName,copy.RestoreChecked(322,w.WorldId,18,cfg,roster).Person(1).FullName);
            copy.Body.Community.Rules.Anchors[0].Name="Other";
            copy.Body.Community.Profiles[0].FullName="Other";
            Assert.Throws<ArgumentException>(()=>copy.RestoreChecked(322,w.WorldId,18,cfg,roster));
            Assert.AreEqual("Fixed",w.Person(1).FullName);
            copy=PopulationArchive.Capture(w);
            copy.Body.People[0].AgeDays++;
            Assert.Throws<ArgumentException>(()=>copy.RestoreChecked(322,w.WorldId,18,cfg,roster));
        }

        [Test]
        public void AuthorAndReservedWorkersWinSeatsBeforeAnyRandomDraw()
        {
            var policy=IdentityLifecycleTests.Config();
            policy.Trades[0].Seats=1;policy.Trades[0].Required=0;
            policy.Trades[2].Seats=1;
            policy.Posts=new[]{new OpeningPost {Person=40,Trade="job.food"}};
            var w=IdentityLifecycleTests.Open(policy:policy);
            Assert.AreEqual("job.food",w.Person(40).Primary);
            Assert.AreEqual("job.study",w.Person(1).Primary);
            for(int i=2;i<40;i++)
                Assert.That(w.Person(i).Primary,Is.Not.EqualTo("job.food").And.Not.EqualTo("job.study"));
            policy.Posts[0].Trade="job.study";
            Assert.Throws<ArgumentException>(()=>IdentityLifecycleTests.Open(policy:policy));
            policy.Posts[0].Person=1;
            Assert.Throws<ArgumentException>(()=>IdentityLifecycleTests.Open(policy:policy));
        }

        // A private contract reuses a learned skill. It cannot change the distribution of general
        // education, invent extra positions in every district or reassign an existing worker.
        private static CivicRules Appointment()
        {
            var cfg=IdentityLifecycleTests.Config();
            cfg.Trades=cfg.Trades.Concat(new[] { new TradeRule {
                Key="job.a_specialist", Skill="skill.read", Required=0, Pay=80, Seats=1,
                StartMinute=320, EndMinute=480, ByAppointment=true
            } }).ToArray();
            return cfg;
        }

        [Test]
        public void AppointmentNeverReshufflesSkillsTalentsOrAutomaticJobs()
        {
            var rules=Appointment();
            rules.Posts=new[]{new OpeningPost{ Person=40,Trade="job.a_specialist" }};
            for(int seed=1;seed<=16;seed++)
            {
                var old=IdentityLifecycleTests.Open(seed);
                var next=IdentityLifecycleTests.Open(seed,reverse:true,policy:rules);
                for(int i=1;i<=40;i++)
                {
                    var a=old.Person(i);var b=next.Person(i);
                    Assert.AreEqual(a.AppearanceSeed,b.AppearanceSeed);
                    Assert.AreEqual(a.FullName,b.FullName);
                    Assert.AreEqual(a.Talent,b.Talent);
                    CollectionAssert.AreEqual(a.Skills,b.Skills);
                    Assert.AreEqual(i==40?"job.a_specialist":a.Primary,b.Primary);
                }
            }
        }

        [Test]
        public void AppointmentNeedsAnOfferAndAFreeSeatBeforeAndAfterRestore()
        {
            var rules=Appointment();
            var w=IdentityLifecycleTests.Open(policy:rules);
            const string key="job.a_specialist";
            for(int i=1;i<=40;i++)Assert.AreNotEqual(key,w.Person(i).Primary);
            Assert.False(w.AcceptTrade(1,key,true,0));
            Assert.True(w.AcceptTrade(2,key,true,0));
            Assert.False(w.AcceptTrade(3,key,true,0));
            var roster=w.Capture().People;
            var archive=PopulationArchive.Capture(w);
            var next=archive.RestoreChecked(322,w.WorldId,18,rules,roster);
            Assert.AreEqual(key,next.Person(2).Primary);
            Assert.False(next.AcceptTrade(3,key,true,0));
            var saved=archive.Body.Community.Rules.Trades;
            int index=Array.FindIndex(saved,x=>x.Key==key);
            saved[index].ByAppointment=false;
            Assert.Throws<ArgumentException>(()=>archive.RestoreChecked(322,w.WorldId,18,rules,roster));
        }

        [Test]
        public void AppointmentsCannotCreateUnknownTrainingOrTakeAnUnqualifiedWorker()
        {
            var rules=Appointment();
            rules.Trades[3].Skill="skill.missing";
            Assert.Throws<ArgumentException>(()=>IdentityLifecycleTests.Open(policy:rules));
            rules=Appointment();
            for(int i=0;i<rules.Trades.Length;i++)rules.Trades[i].ByAppointment=true;
            Assert.Throws<ArgumentException>(()=>IdentityLifecycleTests.Open(policy:rules));
            rules=Appointment();
            rules.Posts=new[]{new OpeningPost{Person=2,Trade="job.a_specialist"}};
            rules.Trades[3].Required=100;
            Assert.Throws<ArgumentException>(()=>IdentityLifecycleTests.Open(policy:rules));
        }

        [Test]
        public void NameChangesDoNotConsumeTheDrawForWorkPersonalityOrAppearance()
        {
            var a=IdentityLifecycleTests.Config();
            var b=IdentityLifecycleTests.Config();
            foreach(var rule in b.Origins)
            {
                rule.Surnames=new[]{"Ouyang"};rule.Given=new[]{"New"};
                rule.Peoples=new[]{"group.a","group.b"};
            }
            var x=IdentityLifecycleTests.Open(policy:a);
            var y=IdentityLifecycleTests.Open(policy:b);
            for(int i=2;i<=40;i++)
            {
                Assert.AreEqual(x.Person(i).AppearanceSeed,y.Person(i).AppearanceSeed);
                Assert.AreEqual(x.Person(i).Primary,y.Person(i).Primary);
                Assert.AreEqual(x.Find(i),y.Find(i));
                CollectionAssert.AreEqual(x.Person(i).Skills,y.Person(i).Skills);
                Assert.IsNotEmpty(y.Person(i).People);
            }
            Assert.AreEqual(y.Person(2).FullName,y.Person(3).FullName);
            Assert.AreNotEqual(y.QualifiedName(2),y.QualifiedName(3));
            b.Origins[0].Given=new[]{new string('t',96)};
            Assert.Throws<ArgumentException>(()=>IdentityLifecycleTests.Open(policy:b));
        }
    }
}
