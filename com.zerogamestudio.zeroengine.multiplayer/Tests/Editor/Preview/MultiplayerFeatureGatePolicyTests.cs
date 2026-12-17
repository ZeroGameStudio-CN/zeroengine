#if ZE_MULTIPLAYER_HAS_PREVIEW
using NUnit.Framework;
using ZeroEngine.Multiplayer.Preview;
using ZeroEngine.Preview;

namespace ZeroEngine.Multiplayer.Tests.Preview
{
    public sealed class MultiplayerFeatureGatePolicyTests
    {
        [Test]
        public void Policy_StaysOffByDefaultAndCouplesSharedWorldToEntryGate()
        {
            var entry = new FeatureGateDescriptor(
                "ze.multiplayer.test.entry",
                "Test Multiplayer Entry",
                FeatureReleaseStage.InDevelopment);
            var shared = new FeatureGateDescriptor(
                "ze.multiplayer.test.shared",
                "Test Shared World",
                FeatureReleaseStage.InDevelopment);

            var policy = new MultiplayerFeatureGatePolicy(entry, shared);
            try
            {
                policy.SetEntryPreviewEnabled(false);
                policy.SetSharedWorldPreviewEnabled(false);

                Assert.That(policy.IsEntryEnabled, Is.False);
                Assert.That(policy.IsSharedWorldEnabled, Is.False);

                policy.SetSharedWorldPreviewEnabled(true);
                Assert.That(policy.IsSharedWorldEnabled, Is.False,
                    "Shared world presentation must not activate while the multiplayer entry gate is off.");

                policy.SetEntryPreviewEnabled(true);
                Assert.That(policy.IsEntryEnabled, Is.True);
                Assert.That(policy.IsSharedWorldEnabled, Is.True);
            }
            finally
            {
                policy.SetSharedWorldPreviewEnabled(false);
                policy.SetEntryPreviewEnabled(false);
            }
        }
    }
}
#endif
