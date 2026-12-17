#if ZE_MULTIPLAYER_HAS_FOGOFWAR
using NUnit.Framework;
using ZeroEngine.FogOfWar;
using ZeroEngine.Multiplayer.FogOfWar;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Tests.FogOfWar
{
    public sealed class MultiplayerFogOfWarBridgeTests
    {
        private sealed class RadiusQuery : IFogVisibilityQuery
        {
            private readonly float _cx, _cy, _r2;
            public RadiusQuery(float cx, float cy, float r) { _cx = cx; _cy = cy; _r2 = r * r; }
            public bool IsVisible(FogPosition p)
            {
                float dx = p.X - _cx;
                float dy = p.Y - _cy;
                return dx * dx + dy * dy <= _r2;
            }
        }

        [Test]
        public void ReplicatedVisionFilter_IsolatesPerSeatAndSupportsSharedTeamUnion()
        {
            var filter = new ReplicatedVisionFilter(VisionSharingMode.PerSeatStrict);
            filter.RegisterSeatVision(0, new RadiusQuery(0f, 0f, 5f), teamId: 1);
            filter.RegisterSeatVision(1, new RadiusQuery(50f, 0f, 5f), teamId: 1);
            filter.RegisterSeatVision(2, new RadiusQuery(50f, 0f, 5f), teamId: 2);

            var enemyNearSeat1 = new NetworkEntityKey(new NetEntityId(7), 1u);
            var pos = new FogPosition(51f, 0f);

            // Strict mode: seat 0 cannot see seat 1's enemy.
            Assert.That(filter.CanSeatObserve(0, enemyNearSeat1, pos), Is.False);
            Assert.That(filter.CanSeatObserve(1, enemyNearSeat1, pos), Is.True);

            // Shared team union: seat 0 shares team 1 with seat 1 -> visible, but unregistered seat 3 stays hidden.
            filter.Mode = VisionSharingMode.SharedTeamUnion;
            Assert.That(filter.CanSeatObserve(0, enemyNearSeat1, pos), Is.True);
            Assert.That(filter.CanSeatObserve(3, enemyNearSeat1, pos), Is.False);
        }
    }
}
#endif
