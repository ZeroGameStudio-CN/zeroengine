using NUnit.Framework;
using ZeroEngine.AI.Life;
using City = ZeroEngine.AI.NPCSchedule.SettlementSimulation;
using P = ZeroEngine.AI.NPCSchedule.SettlementSimulation.Point;

namespace ZeroEngine.AI.Tests
{
    public sealed class SettlementWeatherTests
    {
        private static WeatherDecision Wet(long person)
        {
            var m=new WeatherMemory{Person=person};
            var x=new LocalExposure {RouteOpen=true,ShelterOpen=true,CanLeave=true,WorkingHands=2,CargoRisk=60};
            var c=new RegionalConditions{Cause=29,Session=1,Revision=1,District=1,Rain=900,Light=1000};
            WeatherResponse.Update(ref m,42,0,c,x);
            return WeatherResponse.Update(ref m,42,5,c,x);
        }

        [Test]
        public void TheSecondWalkerReservesAnotherCoveredPlaceAndWalksThere()
        {
            var town=new City(new[]{
                new City.Site(default,default,0),
                new City.Site(new P(5,0),default,1,60,.95f),
                new City.Site(new P(-6,0),default,1,60,.9f),
                new City.Site(new P(0,1),default,1,30,.3f)
            },new[]{new City.Path(0,1),new City.Path(0,2),new City.Path(0,3)},9201);
            var a=town.Add(new P(.2f,0),new P(1,0),1.6f,.25f,1,30);
            var b=town.Add(new P(-.3f,0),new P(-1,0),1.6f,.25f,1,30);
            town.SetPersonalWeather(a,Wet(44),0,false);
            town.SetPersonalWeather(b,Wet(45),0,false);
            Assert.False(town.TrySeekCover(a,0));
            Assert.True(town.TrySeekCover(a,1));
            Assert.True(town.TrySeekCover(b,1));
            Assert.AreEqual(a,town.Owner(1));
            Assert.AreEqual(b,town.Owner(2));
            Assert.Zero(town.Arrivals);
            for(int i=0;i<145;i++)town.Tick(.05f,new P(30,30),1,.9f,false);
            Assert.AreEqual(2,town.Arrivals);
            Assert.Greater(town.Sample(a).Distance,4);
            Assert.Greater(town.Sample(b).Distance,5);
        }

        private static int Chats(int group)
        {
            var town=new City(new[]{
                new City.Site(new P(0,0),default,0),new City.Site(new P(0,1.35f),default,0),
                new City.Site(new P(20,0),default,1,30,.96f),new City.Site(new P(20,1.35f),default,1,30,.96f)
            },new[]{new City.Path(0,2),new City.Path(1,3)},9);
            var a=town.Add(default,new P(1,0),.45f,.23f,1,40);
            var b=town.Add(new P(0,1.35f),new P(1,0),.45f,.23f,1,40);
            town.SetPersonalWeather(a,Wet(53),1,false);
            town.SetPersonalWeather(b,Wet(54),group,false);
            Assert.True(town.TryApproach(a,2,1));
            Assert.True(town.TryApproach(b,3,1));
            for(int i=0;i<340;i++)town.Tick(.05f,new P(40,40),1,.95f,true);
            return town.Conversations;
        }

        [Test]
        public void TheRainDoesNotMuteConversationsUnderOneContinuousAwning()
        {
            Assert.Zero(Chats(0));
            Assert.Zero(Chats(2));
            Assert.Greater(Chats(1),0);
        }
    }
}
