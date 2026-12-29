using System;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class IdentityLifecycleTests
    {
        internal static OriginRule Origin(string key, int from, int seats)
        {
            return new OriginRule {
                Key = key, District = from, Permits = seats, Weight = 10, FirstEra = 1, LastEra = 3,
                Birthplace = "place." + key, Culture = "culture." + key, Language = "lang." + key,
                Surnames = new[] { "An", "Da", "Lu" }, Given = new[] { "Qi", "Jo", "Li", "Lan" }
            };
        }
        internal static CivicRules Config() => new CivicRules {
            Edition = "rules.test", Era = 2, HomeOrigin = "home", AgeVariationYears = 3,
            Origins = new[] { Origin("home",1,100), Origin("traveller",2,4) },
            Trades = new[] {
                new TradeRule { Key="job.food", Skill="skill.cook", Required=10, Pay=4, Seats=200, StartMinute=300, EndMinute=720 },
                new TradeRule { Key="job.dock", Skill="skill.haul", Required=10, Pay=5, Seats=200, StartMinute=820, EndMinute=1030 },
                new TradeRule { Key="job.study", Skill="skill.read", Required=10, Pay=5, Seats=200, StartMinute=300, EndMinute=780 }
            },
            HistoryStarts = new[] { "upbringing.guild", "upbringing.farm" },
            Anchors = new[] {new AuthoredResident { Person = 1, Key="story.one", Name="Fixed", Origin="home", Occupation="job.study" }}
        };

        internal static PopulationDirector Open(long seed=18, bool reverse=false, bool open=true, CivicRules policy=null, int n=40)
        {
            var data=policy ?? Config();
            var rules=PopulationRules.Default;
            rules.ElderMortalityAt65=rules.BackgroundMortality=rules.IllnessPerYear=0;
            rules.NewHouseholdDelay=rules.MinimumResidence=0;
            rules.FormationPerYear=0;
            rules.AnnualMeetings=0;
            rules.GrowthPerYear=99;
            rules.GrowthWait=5;
            var people = Enumerable.Range(1,n).Select(i=>new LifeRecord {
                Id=i, District=1, Household=i==3 ? 2:i, AgeDays=27*360,
                Permissions=LifePermissions.Ordinary, StoryProtected=i==1,
                Empathy=50, Resolve=37, Sociability=45, Skill=36,
                Partner=i==2?3:i==3?2:0
            }).ToArray();
            if(reverse){Array.Reverse(people);Array.Reverse(data.Origins);Array.Reverse(data.Trades);Array.Reverse(data.HistoryStarts);}
            var d=new DistrictSupply {Id=1,Beds=n+10,Jobs=n+10,Water=n*8,Meals=n*4,CareSlots=2};
            return PopulationDirector.CreateCommunity(322,"world.example",seed,rules,people,new[] {d},Array.Empty<TravelCorridor>(),
                data, open ? new[] { new ArrivalWindow("traveller",1,4,1000) } : Array.Empty<ArrivalWindow>());
        }

        [Test]
        public void OpeningDependsOnSeedButNotInputOrderOrViewBindings()
        {
            var a=Open();var b=Open(reverse:true);var c=Open(19);
            int changed=0;
            for(int i=0;i<a.Count;i++)
            {
                long id=a.At(i).Id;
                var x=a.Person(id);var y=b.Person(id);var z=c.Person(id);
                Assert.AreEqual(x.FullName,y.FullName);
                Assert.AreEqual(x.AppearanceSeed,y.AppearanceSeed);
                Assert.AreEqual(x.Primary,y.Primary);
                Assert.AreEqual(a.At(i),b.At(i));
                if(x.FullName!=z.FullName || x.HistoryStart!=z.HistoryStart) changed++;
                if(i>0) Assert.AreNotEqual(x.AppearanceSeed,z.AppearanceSeed);
            }
            Assert.Greater(changed,10);
            Assert.AreEqual("Fixed",a.Person(1).FullName);
            Assert.AreEqual("story.one",a.Person(1).AuthoredKey);
            Assert.IsEmpty(a.Person(1).AppearanceSeed);
            Assert.AreEqual(27*360,a.Find(1).AgeDays);
            Assert.Greater(a.Bonds,0);
        }

        [Test]
        public void ForeignOriginsRequireAnApprovedWindowAndCapacity()
        {
            var closed=Open(open:false,n:150);
            var x=Open(n:150);
            int total=0;
            for(int i=0;i<x.Count;i++)
            {
                var id=x.At(i).Id;
                Assert.AreEqual("home",closed.Person(id).Origin);
                if (x.Person(id).Origin=="traveller") total++;
                Assert.AreEqual(1,x.At(i).OriginDistrict);
            }
            Assert.That(total,Is.InRange(1,4));
            var config=Config();config.Era=4;
            Assert.Throws<ArgumentException>(()=>Open(policy:config));
        }

        [Test]
        public void ANewbornHasAnIdentityImmediatelyAndMarriageRequiresSeparateConsent()
        {
            var w=Open();
            Assert.False(w.Person(2).Married);
            Assert.False(w.Marriage(2,3,true,false));
            Assert.True(w.Marriage(2,3,true,true));
            Assert.True(w.Person(3).Married);
            var first=w.NextIdentity;
            w.AdvanceTo(45,50);
            Assert.Greater(w.Count,40);
            var child=w.Person(first);
            Assert.AreEqual(first,child.Person);
            Assert.True(w.Find(first).ParentA==2 && w.Find(first).ParentB==3);
            Assert.IsNotEmpty(child.AppearanceSeed);
            Assert.IsEmpty(child.Primary);
            Assert.AreEqual(w.Person(2).FamilyName,child.FamilyName);
            Assert.AreEqual(0,child.Skills.Sum(x=>x.WorkMinutes));
            var archive=PopulationArchive.Capture(w);
            Array.Reverse(archive.Body.People);
            var after=archive.RestoreCommunity(322,"world.example","rules.test");
            Assert.AreEqual(child.AppearanceSeed,after.Person(first).AppearanceSeed);
            Assert.AreEqual(child.FullName,after.Person(first).FullName);
            Assert.AreEqual(1,after.Person(2).ChildrenBorn);
            Assert.True(after.Person(2).Married);
        }

        [Test]
        public void AuthoredLocksAndMissingProfileCannotBeSilentlyReplaced()
        {
            var cfg=Config();cfg.Anchors=Array.Empty<AuthoredResident>();
            Assert.Throws<ArgumentException>(()=>Open(policy:cfg));
            var w=Open();var before=w.Find(1);
            w.AdvanceTo(360,360);
            Assert.AreEqual(before.Skill,w.Find(1).Skill);
            Assert.AreEqual(before.AgeDays,w.Find(1).AgeDays);
            Assert.False(w.Rename(1,"Other"));
            var record=PopulationArchive.Capture(w);
            Assert.Throws<ArgumentException>(()=>record.RestoreCommunity(322,"another","rules.test"));
            Assert.Throws<ArgumentException>(()=>record.RestoreCommunity(322,"world.example","other"));
            record.Body.Community.Profiles[0].FullName="Changed";
            Assert.Throws<ArgumentException>(()=>record.Restore(322));
            record=PopulationArchive.Capture(w);
            record.Body.Community.Profiles[1].AppearanceSeed="0000000000000000";
            Assert.Throws<ArgumentException>(()=>record.Restore(322));
            record=PopulationArchive.Capture(w);
            record.Body.Community=null;
            Assert.Throws<ArgumentException>(()=>record.Restore(322));
        }

        [Test]
        public void OccupationsAreContractsNotTheLastTaskAndOneReceiptTeachesOnlyOnce()
        {
            var w=Open();
            var x=w.Person(2);
            Assert.True(w.Rename(2,"New Name"));
            Assert.AreEqual(x.FullName,w.Person(2).PreviousName);
            var next=x.Primary=="job.dock"?"job.food":"job.dock";
            Assert.False(w.AcceptTrade(2,next,false,90));
            Assert.True(w.AcceptTrade(2,next,false,15));
            Assert.False(w.AcceptTrade(2,next,false,15));
            Assert.False(w.AcceptTrade(1,next,true,0));
            var job=w.Person(2);
            Assert.AreEqual(x.Primary,job.Primary);
            Assert.AreEqual(next,job.Secondary);
            var done=new WorkProof(1,2,w.Day,next,120);
            Assert.AreEqual(WorkStatus.Applied,w.ConfirmWork(done));
            Assert.AreEqual(WorkStatus.Replay,w.ConfirmWork(done));
            Assert.AreEqual(WorkStatus.Conflict,w.ConfirmWork(new WorkProof(1,2,w.Day,next,140)));
            Assert.AreEqual(120,w.Person(2).Skills.Sum(k=>k.WorkMinutes));
            Assert.True(w.AcceptTrade(2,next,true,0));
            Assert.AreEqual(next,w.Person(2).Primary);
            Assert.AreEqual(x.Primary,w.Person(2).LastTrade);
            Assert.AreEqual(x.AppearanceSeed,w.Person(2).AppearanceSeed);
            Assert.AreEqual(120,w.Person(2).Skills.Sum(k=>k.WorkMinutes));
            var save=PopulationArchive.Capture(w);
            Assert.AreEqual(WorkStatus.Replay,save.Restore(322).ConfirmWork(done));
        }
    }
}
