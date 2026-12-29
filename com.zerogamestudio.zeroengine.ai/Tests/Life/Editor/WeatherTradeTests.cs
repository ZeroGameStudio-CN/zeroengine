using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class WeatherTradeTests
    {
        private static RegionalConditions Rain()=>new RegionalConditions {
            Session=7,District=2,Cause=401,Revision=1,Since=0,Rain=800,Light=1000
        };
        private static LocalExposure Walker()=>new LocalExposure {
            OwnsShield=true,ShieldUsable=true,Protection=900,RouteOpen=true,CanLeave=true,
            WalkMinutes=5,ShelterOpen=true,Resolve=34,Spendable=15,Quote=10,Limit=14
        };
        private static MarketPolicy Rules()=>new MarketPolicy {
            Goods="gear",BasePrice=10,UnitCost=5,StallCost=4,MaxPremium=400,Elasticity=500,Step=1,Review=4,
            DemandWindow=20,Threshold=2,MinimumDuration=2,QuoteLife=6,Capacity=16
        };

        [Test]
        public void OneWeatherChangeHasOneSourceAndDoesNotOverwriteFutureOrOtherDistrictStates()
        {
            var w=new ClimateDirectory(7);
            var f=Rain();
            Assert.AreEqual(ClimateResult.Applied,w.Receive(f,0));
            Assert.AreEqual(ClimateResult.Duplicate,w.Receive(f,0));
            f.Rain=900;
            Assert.AreEqual(ClimateResult.Conflict,w.Receive(f,1));
            f.Revision++;f.Since=10;
            Assert.AreEqual(ClimateResult.Future,w.Receive(f,8));
            Assert.AreEqual(ClimateResult.Applied,w.Receive(f,10));
            var other=ClimateDirectory.Restore(7,10,w.Capture());
            Assert.True(other.TryGet(2,out var current));
            Assert.AreEqual(900,current.Rain);
            Assert.AreEqual(ClimateResult.Stale,other.Receive(Rain(),10));
            f.Session=9;
            Assert.AreEqual(ClimateResult.WrongSource,other.Receive(f,11));
            Assert.Throws<ArgumentException>(()=>ClimateDirectory.Restore(9,10,w.Capture()));
        }

        [Test]
        public void TimePartitionCannotChangeMoistureAndAnAnimationIsNotEquipment()
        {
            var m=new WeatherMemory{Person=2};var a=Walker();var f=Rain();
            WeatherResponse.Update(ref m,83,0,f,a);
            var fast=m;
            for(int t=1;t<=72;t++)WeatherResponse.Update(ref m,83,t,f,a);
            var d=WeatherResponse.Update(ref fast,83,72,f,a);
            Assert.AreEqual(WeatherAction.OpenShield,d.Action);
            Assert.AreEqual(fast.Wetness,m.Wetness);
            Assert.AreEqual(800,m.Exposure);
            a.ShieldOpen=true;
            WeatherResponse.Update(ref m,83,72,f,a);
            Assert.AreEqual(80,m.Exposure);
            a.WorkingHands=2;
            Assert.AreEqual(WeatherAction.CloseShield,WeatherResponse.Update(ref m,83,73,f,a).Action);
            Assert.AreEqual(800,m.Exposure);
            f.Rain=0;f.Revision++;f.Cause++;f.Since=80;
            WeatherResponse.Update(ref m,83,80,f,a);
            var damp=m.Wetness;
            WeatherResponse.Update(ref m,83,200,f,a);
            Assert.Greater(damp,m.Wetness);
            Assert.Greater(m.Wetness,0);
        }

        [Test]
        public void HandsHazardAndAuthorityGateTheSameRain()
        {
            var x=Walker();var c=Rain();
            WeatherAction Read(LocalExposure who)
            {
                var m=new WeatherMemory{Person=5};
                WeatherResponse.Update(ref m,1,0,c,who);
                return WeatherResponse.Update(ref m,1,6,c,who).Action;
            }
            Assert.AreEqual(WeatherAction.OpenShield,Read(x));
            x.WorkingHands=2;x.CargoRisk=95;
            Assert.AreEqual(WeatherAction.SeekCover,Read(x));
            x.ShelterOpen=false;
            Assert.AreEqual(WeatherAction.GuardCargo,Read(x));
            x.OwnsShield=false;x.WorkingHands=0;x.CanBuy=true;x.DelayCost=80;
            Assert.AreEqual(WeatherAction.SeekSeller,Read(x));
            x.Spendable=1;
            Assert.AreNotEqual(WeatherAction.SeekSeller,Read(x));
            x.Indoors=true;
            Assert.AreEqual(WeatherAction.Continue,Read(x));
            x=Walker();x.AtRisk=true;
            c.Flood=900;
            Assert.AreEqual(WeatherAction.Evacuate,Read(x));
            x.OnVessel=true;
            Assert.AreEqual(WeatherAction.Continue,Read(x));
            x.OnVessel=false;x.StoryControl=true;
            Assert.AreEqual(WeatherAction.Continue,Read(x));
        }

        [Test]
        public void AFireCanInterruptButCannotClearTheRainOrTeleportTheWitness()
        {
            var c=Rain();var x=Walker();x.WorkingHands=2;
            var m=new WeatherMemory{Person=27};
            WeatherDecision At(long t,bool danger)=>WeatherResponse.Update(ref m,9,t,c,x,danger);
            At(0,false);
            Assert.AreEqual(WeatherAction.SeekCover,At(8,false).Action);
            Assert.AreEqual(WeatherAction.YieldToEmergency,At(9,true).Action);
            x.RouteOpen=false;
            Assert.AreEqual(WeatherAction.ChangeRoute,At(10,false).Action);
            x.RouteOpen=true;x.Cover=1000;
            At(11,false);Assert.AreEqual(WeatherAction.StaySheltered,At(17,false).Action);
            Assert.Greater(m.Wetness,0);
            Assert.AreEqual(2,x.WorkingHands);
            var times=new HashSet<long>();
            for(int i=1;i<48;i++)
            {
                var other=new WeatherMemory {Person=i};
                WeatherResponse.Update(ref other,77,0,c,x);
                times.Add(other.Review);
            }
            Assert.GreaterOrEqual(times.Count,3);
        }

        [Test]
        public void ProtectedEssentialsAndEmptyShelvesDoNotRaisePrices()
        {
            var policy=Rules();policy.Essential=true;
            var m=new RegionalMarket(7,2,policy);
            m.Inquire(10,20,20,true,true);m.Inquire(14,20,20,true,true);
            m.Advance(6);
            Assert.False(m.Reprice(0,true));
            Assert.IsNull(m.Reserve(1,10,0,true));
            m.Advance(10);
            Assert.False(m.Reprice(1,true));
            Assert.AreEqual(10,m.Price);
            m.Advance(36);
            Assert.Zero(m.Interest);
        }

        [Test]
        public void AnOrderIsDistinctFromDemandAndTheLastUnitCanOnlyBePaidOnce()
        {
            var m=new RegionalMarket(7,2,Rules());
            for(int i=0;i<20;i++)m.Inquire(10,14,20,true,true);
            Assert.AreEqual(1,m.Interest);
            Assert.False(m.Inquire(13,9,15,true,true));
            m.Inquire(11,18,20,true,true);m.Inquire(12,18,20,true,true);
            Assert.False(m.ShouldOpen(1,2,1000,20,true,true));
            m.Advance(2);
            Assert.True(m.ShouldOpen(1,2,1000,20,true,true));
            Assert.False(m.ShouldOpen(1,2,1000,20,false,true));
            Assert.False(m.ShouldOpen(1,2,1000,20,true,false));
            m.Advance(4);
            Assert.True(m.Reprice(1,true));
            Assert.AreEqual(11,m.Price);
            var t=m.Reserve(9,10,1,true);
            Assert.NotNull(t);
            Assert.IsNull(m.Reserve(9,12,1,true));
            var copy=RegionalMarket.Restore(7,2,Rules(),m.Capture());
            int paid=0;
            Assert.False(copy.TrySettle(t,10,9,h=>true));
            var actual=copy.Held(10);
            copy.Advance(8);copy.Reprice(6,true);
            Assert.AreEqual(10,copy.Price);
            Assert.False(copy.TrySettle(actual,10,9,h=>false));
            Assert.True(copy.TrySettle(actual,10,9,h=>
            {
                Assert.False(copy.TrySettle(actual,10,9,u=>true));
                paid+=h.Price;return true;
            }));
            Assert.AreEqual(11,paid);
            Assert.False(copy.TrySettle(actual,10,9,h=>true));
            var expired=copy.Reserve(9,11,1,true);
            copy.Advance(14);
            Assert.False(copy.TrySettle(expired,11,9,h=>true));
        }

        [Test]
        public void ShortTermMeasuresRespectCashAndRiskAndCauseChainsCannotLoop()
        {
            var high=new DistrictLoss(300,0,240,900,0,50);
            var good=new DistrictLoss(50,0,10,50,0,5);
            var bad=new DistrictLoss(0,0,0,0,0,60);
            var proposals=new[]{
                new DistrictOption(DistrictMeasure.Hire,120,2,3,true,true,true,good,good),
                new DistrictOption(DistrictMeasure.OrderGoods,5,2,5,true,true,true,bad,good),
                new DistrictOption(DistrictMeasure.OpenCover,10,3,5,true,true,true,good,good)
            };
            Assert.AreEqual(DistrictMeasure.OpenCover,DistrictCoordinator.Plan(high,high,proposals,128,20,DistrictMeasure.None));
            Assert.AreEqual(DistrictMeasure.None,DistrictCoordinator.Plan(high,high,proposals,108,100,DistrictMeasure.None));
            var chain=new EffectWindow(84,2,3,1);
            Assert.AreEqual(EffectStatus.Accepted,chain.TryRecord(3,1,0,out var first));
            Assert.AreEqual(EffectStatus.Duplicate,chain.TryRecord(3,1,0,out _));
            Assert.AreEqual(EffectStatus.Deferred,chain.TryRecord(3,2,first.Number,out _));
            var next=EffectWindow.Restore(84,2,3,1,chain.Capture());
            Assert.AreEqual(EffectStatus.Accepted,next.TryRecord(3,2,first.Number,out var second));
            Assert.AreEqual(EffectStatus.TooDeep,next.TryRecord(4,1,second.Number,out _));
        }
    }
}
