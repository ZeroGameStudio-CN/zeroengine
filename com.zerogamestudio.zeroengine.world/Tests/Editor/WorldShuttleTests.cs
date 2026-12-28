using System;
using NUnit.Framework;
using ZeroEngine.World;

namespace ZeroEngine.Tests.World
{
    public sealed class WorldShuttleTests
    {
        [Test]
        public void EmptyRecallDoesNotMovePassengers()
        {
            var s = new WorldShuttle(1, 6);
            Assert.IsTrue(s.Request(true));
            Assert.IsFalse(s.Carrying);
            s.Advance(3, true);
            Assert.AreEqual(.5f, s.RoutePosition);
            s.Advance(5, false);
            Assert.IsTrue(s.AtSecondStop);
            Assert.AreEqual(1, s.Arrivals);
            Assert.AreEqual(0, s.Trips);
            Assert.AreEqual(WorldShuttle.Phase.Berthed, s.State);
        }

        [Test]
        public void RespectsDepartureLockAndRejectsRepeatInput()
        {
            var s = new WorldShuttle(1, 4);
            Assert.IsTrue(s.Request(false));
            Assert.IsFalse(s.Request(true));
            s.Advance(.5f, false);
            Assert.AreEqual(.5f, s.BoardingAmount);
            s.Advance(300, false);
            Assert.AreEqual(WorldShuttle.Phase.AwaitingClearance, s.State);
            Assert.AreEqual(0f, s.RoutePosition);
            s.Advance(1, true);
            Assert.AreEqual(.25f, s.RoutePosition);
            s.Advance(3.5f, false);
            Assert.AreEqual(1f, s.RoutePosition);
            Assert.AreEqual(.5f, s.BoardingAmount);
            s.Advance(.5f, false);
            Assert.AreEqual(1, s.Trips);
            Assert.IsFalse(s.Carrying);
        }

        [Test]
        public void OneTickAndSmallStepsAgreeInBothDirections()
        {
            var s = new WorldShuttle(.5f, 4);
            s.Request(false);
            s.Advance(5, true);
            Assert.AreEqual(1, s.Trips);
            s.Request(true);
            for(int i=0;i<40;i++) s.Advance(.125f, true);
            Assert.AreEqual(2, s.Trips);
            Assert.AreEqual(2, s.Arrivals);
            Assert.IsFalse(s.AtSecondStop);
            Assert.AreEqual(0, s.RoutePosition);
        }

        [Test]
        public void RejectsNonFiniteDurationsAndDeltas()
        {
            Assert.Throws<ArgumentOutOfRangeException>(()=>new WorldShuttle(0,1));
            Assert.Throws<ArgumentOutOfRangeException>(()=>new WorldShuttle(1,float.NaN));
            var s=new WorldShuttle(1,1);
            Assert.Throws<ArgumentOutOfRangeException>(()=>s.Advance(float.PositiveInfinity,true));
        }
    }
}
