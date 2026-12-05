#if UNITY_INCLUDE_TESTS && ZEROENGINE_MULTIPLAYER_FISHNET
using FishNet.Managing.Transporting;
using NUnit.Framework;
using ZeroEngine.Multiplayer.FishNet;

namespace ZeroEngine.Multiplayer.Tests.FishNet
{
    public sealed class FishNetNetworkSimulatorTests
    {
        [Test]
        public void RuntimeSettingsAreAppliedAndResumeAfterBlackout()
        {
            float now = 0f;
            var settings = new FishNetNetworkSimulator(() => now);
            var target = new LatencySimulator();

            Assert.That(settings.TryConfigure(target, 200, 40, 10f, 15f, out _), Is.True);
            Assert.That(target.GetEnabled(), Is.True);
            Assert.That(target.GetLatency(), Is.EqualTo(100L));
            Assert.That(target.GetPacketLost(), Is.EqualTo(0.1d).Within(0.0001d));
            Assert.That(target.GetOutOfOrder(), Is.EqualTo(0.15d).Within(0.0001d));

            now = 0.5f;
            settings.Tick(target);
            Assert.That(target.GetLatency(), Is.EqualTo(110L));

            Assert.That(settings.TryInjectBlackout(target, 2f, out _), Is.True);
            Assert.That(target.GetPacketLost(), Is.EqualTo(1d));
            now = 2.75f;
            settings.Tick(target);
            Assert.That(target.GetPacketLost(), Is.EqualTo(0.1d).Within(0.0001d));
            Assert.That(target.GetOutOfOrder(), Is.EqualTo(0.15d).Within(0.0001d));

            Assert.That(settings.TryConfigure(target, 0, 0, 0f, 0f, out _), Is.True);
            Assert.That(target.GetEnabled(), Is.False);
        }

        [Test]
        public void InvalidSamplesLeaveExistingSettingsIntact()
        {
            var settings = new FishNetNetworkSimulator(() => 0f);
            var target = new LatencySimulator();

            Assert.That(settings.TryConfigure(target, 200, 0, 5f, 0f, out _), Is.True);
            Assert.That(settings.TryConfigure(target, 100, 0, float.NaN, 0f, out var error), Is.False);
            Assert.That(error, Does.Contain("Packet loss"));
            Assert.That(settings.TryInjectBlackout(target, float.PositiveInfinity, out _), Is.False);
            Assert.That(target.GetLatency(), Is.EqualTo(100L));
            Assert.That(target.GetPacketLost(), Is.EqualTo(0.05d).Within(0.0001d));
        }
    }
}
#endif
