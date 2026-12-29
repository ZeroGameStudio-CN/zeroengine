using NUnit.Framework;
using ZeroEngine.Multiplayer.Replication;

namespace ZeroEngine.Multiplayer.Replication.Tests
{
    public class MultiplayerPresentationBudgetPolicyTests
    {
        [Test]
        public void Evaluate_ScalesCleanlyAcrossStandardCrowdAndLargeCrowdTiers()
        {
            var std = MultiplayerPresentationBudgetPolicy.Evaluate(4);
            Assert.AreEqual(MultiplayerPresentationBudgetTier.Standard, std.Tier);
            Assert.AreEqual(1.0f, std.RemoteSecondaryKeepRate, 1e-4f);
            Assert.IsTrue(float.IsPositiveInfinity(std.MaxCosmeticDistanceFromLocal));

            var crowd = MultiplayerPresentationBudgetPolicy.Evaluate(6);
            Assert.AreEqual(MultiplayerPresentationBudgetTier.Crowd, crowd.Tier);
            Assert.Less(crowd.RemoteSecondaryKeepRate, std.RemoteSecondaryKeepRate);
            Assert.Less(crowd.MaxRemoteSecondaryCuesPerTick, std.MaxRemoteSecondaryCuesPerTick);

            var large = MultiplayerPresentationBudgetPolicy.Evaluate(8);
            Assert.AreEqual(MultiplayerPresentationBudgetTier.LargeCrowd, large.Tier);
            Assert.Less(large.RemoteSecondaryKeepRate, crowd.RemoteSecondaryKeepRate);
            Assert.AreEqual(1, large.MaxBloodCuesPerBatch);
            Assert.AreEqual(20f, large.MaxCosmeticDistanceFromLocal, 1e-4f);
        }

        [Test]
        public void ShouldEmitCue_AlwaysAllowsLocalAndGameplayCritical_ThrottlesFarRemoteCosmeticsIn8P()
        {
            var large = MultiplayerPresentationBudgetPolicy.Evaluate(8);

            // Local actor and Gameplay/Critical cues are NEVER suppressed, even past per-tick cap and far away.
            Assert.IsTrue(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: true, MultiplayerPresentationCueImportance.Cosmetic, 99f, 999u, remoteSecondaryEmittedThisTick: 100));
            Assert.IsTrue(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: false, MultiplayerPresentationCueImportance.Gameplay, 99f, 999u, remoteSecondaryEmittedThisTick: 100));
            Assert.IsTrue(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: false, MultiplayerPresentationCueImportance.Critical, 99f, 999u, remoteSecondaryEmittedThisTick: 100));

            // Far remote cosmetic is spatially culled in 8P LargeCrowd.
            Assert.IsFalse(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: false, MultiplayerPresentationCueImportance.Cosmetic, 25f, 1u, remoteSecondaryEmittedThisTick: 0));

            // Near remote secondary respects keep rate (0.45 -> <450 passes, >=450 throttled) and tick cap.
            Assert.IsTrue(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: false, MultiplayerPresentationCueImportance.Secondary, 5f, 100u, remoteSecondaryEmittedThisTick: 0));
            Assert.IsFalse(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: false, MultiplayerPresentationCueImportance.Secondary, 5f, 800u, remoteSecondaryEmittedThisTick: 0));
            Assert.IsFalse(MultiplayerPresentationBudgetPolicy.ShouldEmitCue(
                large, isLocalActor: false, MultiplayerPresentationCueImportance.Secondary, 5f, 100u, remoteSecondaryEmittedThisTick: large.MaxRemoteSecondaryCuesPerTick));
        }
    }
}
