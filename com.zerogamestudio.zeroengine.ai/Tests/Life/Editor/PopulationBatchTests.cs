using System;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class PopulationBatchTests
    {
        private static PopulationDirector Open(int count)
        {
            var seed = new LifeRecord[count];
            var rules = PopulationRules.Default;
            rules.HistoryLimit = 8;
            rules.SocialLimit = Math.Max(100, 20 * count);
            for (int i=0;i<count;i++)
                seed[i]=new LifeRecord { Id=i+1, Household=i+1, District=1, Permissions=LifePermissions.Work, AgeDays=25*rules.Year };
            var area = new DistrictSupply { Id=1, Jobs=count, Beds=count, Meals=count*2, Water=count*4 };
            return new PopulationDirector(5,7,rules,seed,new[] { area },Array.Empty<TravelCorridor>());
        }

        [Test]
        public void OneDayCanExceedTheDiagnosticRingWithoutLosingAnyReceipts()
        {
            var world=Open(1160);
            world.RequireDelivery();
            Assert.False(world.AdvanceTo(3,3));
            Assert.AreEqual(1,world.Day);
            Assert.AreEqual(1160,world.Pending.Count);
            Assert.False(world.TryEvent(1,out _));
            for(int i=0;i<1160;i++)
            {
                var fact=world.Pending.At(i);
                Assert.AreEqual(i+1,fact.Number);
                Assert.AreEqual(i+1,fact.Person);
                Assert.AreEqual(PopulationEventType.Worker,fact.Kind);
            }
            Assert.Throws<InvalidOperationException>(()=>world.AdvanceTo(2,1));
            var snapshot=PopulationArchive.Capture(world);
            var restored=snapshot.Restore(5);
            Assert.False(restored.Acknowledge(world.Pending));
            var batch=restored.Pending;
            Assert.True(restored.Acknowledge(batch));
            Assert.False(restored.Acknowledge(batch));
            Assert.True(restored.AdvanceTo(3,2));
            Assert.Null(restored.Pending);
            Assert.AreEqual(1160,PopulationArchive.Capture(restored).Restore(5).LastEvent);
            Assert.AreEqual(1,world.Day);
        }

        [Test]
        public void MissingOrCorruptedReceiptsFailClosedWithoutReplayingTheDay()
        {
            var world=Open(55);
            world.RequireDelivery();
            world.AdvanceTo(1,1);
            var s=world.Capture();
            s.Undelivered[0].Number++;
            Assert.Throws<ArgumentException>(()=>PopulationDirector.Restore(5,s));
            s=world.Capture();
            s.Undelivered[54].Person=3;
            Assert.Throws<ArgumentException>(()=>PopulationDirector.Restore(5,s));
            s=world.Capture();
            s.DeliveryRequired=false;
            Assert.Throws<ArgumentException>(()=>PopulationDirector.Restore(5,s));
            s=world.Capture();
            s.Undelivered=Array.Empty<PopulationEvent>();
            Assert.Throws<ArgumentException>(()=>PopulationDirector.Restore(5,s));
            Assert.AreEqual(55,world.Pending.Count);
        }
    }
}
