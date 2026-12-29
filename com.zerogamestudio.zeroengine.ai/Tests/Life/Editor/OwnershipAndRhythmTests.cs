using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class OwnershipAndRhythmTests
    {
        [Test]
        public void AFailedReceiptCannotLoseADebtAndNoOwnerCanTakeAnUnstaffedDepositTwice()
        {
            var office=new ServiceCharter{Key="shop",Founder=3,Qualification="job.store",MaximumClaims=4};
            var rights=new ServiceRights(office);
            Assert.True(rights.Employ(0,6,true));
            var bill=new ServiceClaim { Number=1,Party=2,Money=7,Units=1,Kind=ServiceClaimType.Deposit };
            Assert.False(rights.Register(1,bill,0,x=>true));
            Assert.False(rights.Register(1,bill,1,x=>false));
            Assert.True(rights.Register(1,bill,1,x=>true));
            Assert.True(rights.Suspend(2,3));
            Assert.False(rights.Transfer(new ServiceChange(3,3,4,true,true,true,false),true,true));
            Assert.True(rights.Transfer(new ServiceChange(3,3,4,true,true,true,true),true,true));
            Assert.Throws<ArgumentException>(()=>ServiceRights.Restore(office,rights.Capture(),3,0));
            var restored=ServiceRights.Restore(office,rights.Capture(),3,1);
            Assert.AreEqual(6,restored.Employee);
            Assert.AreEqual(7,restored.Owed);
            Assert.AreEqual(1,restored.ReservedUnits);
            Assert.False(restored.Fulfill(4,1,2,x=>false));
            Assert.True(restored.Fulfill(4,1,2,x=>true));
            Assert.False(restored.Fulfill(5,1,2,x=>true));
            Assert.Zero(restored.ReservedUnits);
            Assert.Zero(restored.Owed);
        }

        [Test]
        public void AClosedRoadOrHighDemandCanOverrideVariety()
        {
            var w=IdentityLifecycleTests.Open();var person=w.Person(2);
            string other=person.Primary=="job.dock"?"job.food":"job.dock";
            Assert.True(w.AcceptTrade(2,other,false,10));
            var urgent=new ShiftOffer(true,true,true,94,8,8);
            var standard=new ShiftOffer(true,true,true,38,10,6);
            var blocked=new ShiftOffer(true,false,true,100,5,300);
            Assert.AreEqual(person.Primary,w.PreferTrade(2,urgent,blocked,90));
            Assert.AreEqual(other,w.PreferTrade(2,standard,urgent,90));
            Assert.AreEqual("",w.PreferTrade(2,blocked,blocked,90));
            Assert.Zero(w.LastWorkReceipt);
        }

        [Test]
        public void UrgentPrivacyBeatsIdleChatButClosedRoomsAndUnavailableFundsCannotBeChosen()
        {
            var need=new ResidentNeedState {Time=40,Privacy=926,Company=800};
            var offers=new[]{new ActivityOffer(1,RoutineNeed.Company,10),
                new ActivityOffer(2,RoutineNeed.Privacy,3,allowed:false),
                new ActivityOffer(3,RoutineNeed.Privacy,8,price:6),
                new ActivityOffer(4,RoutineNeed.Privacy,12)};
            Assert.True(DailyRoutine.Choose(need,offers,5,60,out var chosen));
            Assert.AreEqual(4,chosen.Id);
            Array.Reverse(offers);
            Assert.True(DailyRoutine.Choose(need,offers,5,60,out chosen));
            Assert.AreEqual(4,chosen.Id);
            Assert.True(DailyRoutine.Choose(need,offers,5,50,out chosen));
            Assert.AreEqual(1,chosen.Id);
            Assert.False(DailyRoutine.Choose(need,offers,5,42,out _));
        }

        [Test]
        public void NoReceiptNoRationsAndNoFreeReliefWithoutAnAvailableSeat()
        {
            var r=new RoutinePolicy{HungerPerMeal=540,ThirstPerDrink=330,PressurePerDrink=165,
                DigestionDelay=36,SleepRelief=3,PrivacyMinutes=8,WashMinutes=10,MealMinutes=16,Relief=1000,
                Awake=new NeedRates{Hunger=1,Thirst=1,Hygiene=1,Fatigue=1},Sleeping=new NeedRates{Fatigue=-3}};
            r.Validate();
            var x=new ResidentNeeds(new ResidentNeedState{Privacy=932});
            DailyRoutine.Background(x,r,0,new LivingReceipt{Person=7},0,false,false);
            var first=x.Capture();
            Assert.AreEqual(1000,first.Hunger);
            Assert.AreEqual(932,first.Privacy);
            var y=new ResidentNeeds(first);
            DailyRoutine.Background(y,r,1440,new LivingReceipt{Person=7,HasShelter=true,Meals=2,Water=4},45,true,true);
            Assert.Less(y.Capture().Hunger,first.Hunger);
            Assert.Less(y.Capture().Privacy,first.Privacy);
        }
    }
}
