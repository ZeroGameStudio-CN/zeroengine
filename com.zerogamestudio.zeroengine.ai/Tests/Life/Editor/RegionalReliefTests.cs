using System;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class RegionalReliefTests
    {
        [Test]
        public void ReliefMovesOnlyAShareOfAnUnusedDailyLimit()
        {
            var limits=new[]{10,56,30};
            var need=new[]{35,16,42};
            Assert.AreEqual(20,RegionalRelief.Allocate(limits,need,50));
            Assert.AreEqual(96,limits.Sum());
            Assert.AreEqual(36,limits[1]);
            Assert.AreEqual(0,RegionalRelief.Allocate(limits,need,0));
            Assert.AreEqual(17,RegionalRelief.Allocate(limits,need,100));
            Assert.AreEqual(96,limits.Sum());
            for(int i=0;i<limits.Length;i++)Assert.GreaterOrEqual(limits[i],need[i]);
            Assert.Throws<ArgumentException>(()=>RegionalRelief.Allocate(limits,limits,0));
        }

        [Test]
        public void AccountingHasTheSameFiniteOpeningAndPreservesProtectedWealth()
        {
            var x=IdentityLifecycleTests.Open();var y=IdentityLifecycleTests.Open(reverse:true);
            var cash=x.AllocateOpening(15);
            Assert.AreEqual(15*x.Count,cash.Sum());
            Assert.AreEqual(15,cash[0]);
            Assert.Greater(cash.Max(),cash.Min());
            CollectionAssert.AreEqual(cash,y.AllocateOpening(15));
            x.AdvanceTo(1,1);
            Assert.Throws<ArgumentException>(()=>x.AllocateOpening(15));
        }
    }
}
