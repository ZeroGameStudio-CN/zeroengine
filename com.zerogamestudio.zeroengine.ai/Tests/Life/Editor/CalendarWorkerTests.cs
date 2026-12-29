using System;
using System.Threading;
using NUnit.Framework;

namespace ZeroEngine.AI.Life.Tests
{
    public sealed class CalendarWorkerTests
    {
        private static void Finish<T>(CalendarWorker<T> worker) where T:class,ICalendarOwner
        {
            Assert.True(SpinWait.SpinUntil(()=>worker.Poll()!=CalendarStatus.Running,10000));
        }

        [Test]
        public void ACoalescedAdvanceMatchesTheSameSeedAndDoesNotExposePartialDays()
        {
            var a=IdentityLifecycleTests.Open();
            var b=IdentityLifecycleTests.Open();
            b.AdvanceTo(88,88);
            var worker=new CalendarWorker<PopulationDirector>(ref a);
            Assert.Null(a);
            Assert.AreEqual(CalendarStatus.Running,worker.Pump(88,10));
            Finish(worker);
            Assert.AreEqual(10,worker.CommittedThrough);
            Assert.AreEqual(78,worker.Backlog);
            worker.Pump(88,88);
            Finish(worker);
            Assert.True(worker.TryDetach(out a));
            Assert.False(worker.TryDetach(out _));
            Assert.AreEqual(88,a.Day);
            CollectionAssert.AreEqual(b.Capture().People,a.Capture().People);
            CollectionAssert.AreEqual(b.Capture().Social.Bonds,a.Capture().Social.Bonds);
            CollectionAssert.AreEqual(b.Capture().Recent,a.Capture().Recent);
        }

        [Test]
        public void AWorkerStopsAtTheFirstUnacknowledgedBatch()
        {
            var a=IdentityLifecycleTests.Open();
            a.RequireDelivery();
            var worker=new CalendarWorker<PopulationDirector>(ref a);
            worker.Pump(30,30);
            Finish(worker);
            Assert.AreEqual(CalendarStatus.ReceiptRequired,worker.Poll());
            Assert.Greater(worker.Backlog,0);
            Assert.True(worker.TryDetach(out a));
            Assert.True(a.Acknowledge(a.Pending));
        }

        private sealed class Broken:ICalendarOwner
        {
            public long Day=>0;
            public bool WaitingForReceipts=>false;
            public void AdvanceOneDay()=>throw new InvalidOperationException("test");
        }
        [Test]
        public void FailedSimulationCanNeverReplaceThePublishedCheckpoint()
        {
            var a=new Broken();
            var worker=new CalendarWorker<Broken>(ref a);
            worker.Pump(3,3);
            Finish(worker);
            Assert.AreEqual(CalendarStatus.Faulted,worker.Poll());
            Assert.NotNull(worker.Fault);
            Assert.False(worker.TryDetach(out a));
            Assert.Null(a);
        }
    }
}
