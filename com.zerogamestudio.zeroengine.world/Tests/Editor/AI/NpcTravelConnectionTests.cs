using NUnit.Framework;
using ZeroEngine.Core;
using ZeroEngine.World.WorldGraph;
using ZeroEngine.AI.NPCSchedule;

namespace ZeroEngine.World.AI.Tests.Editor
{
    public sealed class NpcTravelConnectionTests
    {
        [Test]
        public void EitherOrderReplayDetachReattachAndIsolation()
        {
            NpcTravelConnection.Register();
            NpcTravelConnection.Register();
            var source = new WorldTravelTimeline();
            var target = new NpcJourneys();
            using var scope = new ModuleConnections();
            using var other = new ModuleConnections();
            var separate = new NpcJourneys();
            other.Offer(separate);
            scope.Offer(source);
            Assert.AreEqual(0, scope.ActiveCount);
            source.Publish(42);
            var held = scope.Offer(target);
            Assert.AreEqual(42, target.Now);
            source.Publish(47);
            Assert.AreEqual(47, target.Now);
            Assert.IsTrue(scope.IsConnected(NpcTravelConnection.Id));
            Assert.AreEqual(1, scope.ActiveCount);
            held.Dispose();
            source.Publish(48);
            Assert.AreEqual(47, target.Now);
            Assert.AreEqual(0, separate.Now);
            Assert.IsFalse(scope.IsConnected(NpcTravelConnection.Id));
            scope.Dispose();
            using var rebound = other.Offer(source);
            Assert.AreEqual(48, separate.Now);
            source.Publish(50);
            Assert.AreEqual(50, separate.Now);
            Assert.AreEqual(1, other.ActiveCount);
        }
    }
}
