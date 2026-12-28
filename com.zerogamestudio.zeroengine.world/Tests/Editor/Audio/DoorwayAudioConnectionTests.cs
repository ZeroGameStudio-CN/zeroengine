using NUnit.Framework;
using ZeroEngine.Core;
using ZeroEngine.World.Presentation;
using ZeroEngine.Audio;

namespace ZeroEngine.World.Audio.Tests.Editor
{
    public sealed class DoorwayAudioConnectionTests
    {
        [Test]
        public void EitherOrderReplayDetachReattachAndIsolation()
        {
            DoorwayAudioConnection.Register();
            DoorwayAudioConnection.Register();
            var source = new WorldDoorwaySample();
            var target = new InteriorAcoustics();
            using var scope = new ModuleConnections();
            using var other = new ModuleConnections();
            var separate = new InteriorAcoustics();
            other.Offer(separate);
            scope.Offer(source);
            Assert.AreEqual(0, scope.ActiveCount);
            var held = scope.Offer(target);
            source.Publish(3, 0, 1, .2f);
            var shelter = target.Shelter;
            Assert.Greater(shelter, .75f);
            Assert.IsTrue(scope.IsConnected(DoorwayAudioConnection.Id));
            Assert.AreEqual(1, scope.ActiveCount);
            held.Dispose();
            source.Publish(-4, 0, 0, 1);
            Assert.AreEqual(shelter, target.Shelter);
            Assert.AreEqual(0f, separate.Shelter);
            Assert.IsFalse(scope.IsConnected(DoorwayAudioConnection.Id));
            scope.Dispose();
            using var rebound = other.Offer(source);
            source.Publish(4, 0, 0, .2f);
            Assert.Greater(separate.Shelter, .75f);
            Assert.AreEqual(1, other.ActiveCount);
        }
    }
}
