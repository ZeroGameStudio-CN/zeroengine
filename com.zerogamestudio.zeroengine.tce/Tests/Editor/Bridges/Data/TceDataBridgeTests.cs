#if ZE_TCE_HAS_DATA
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.BuffSystem;
using ZeroEngine.BuffSystem.Runtime;
using ZeroEngine.StatSystem;
using ZeroEngine.TCE;
using ZeroEngine.TCE.Data;

namespace ZeroEngine.TCE.Tests.Data.Editor
{
    [TestFixture]
    public sealed class TceDataBridgeTests
    {
        private BuffData _finiteBuff;
        private BuffData _permanentBuff;

        [SetUp]
        public void SetUp()
        {
            _finiteBuff = ScriptableObject.CreateInstance<BuffData>();
            _finiteBuff.BuffId = "bridge_timestop";
            _finiteBuff.Duration = 4f;
            _finiteBuff.MaxStacks = 3;
            _finiteBuff.ExpireMode = BuffExpireMode.RemoveAllStacks;

            _permanentBuff = ScriptableObject.CreateInstance<BuffData>();
            _permanentBuff.BuffId = "bridge_perm";
            _permanentBuff.Duration = 0f;
            _permanentBuff.MaxStacks = 1;
        }

        [TearDown]
        public void TearDown()
        {
            if (_finiteBuff != null) Object.DestroyImmediate(_finiteBuff);
            if (_permanentBuff != null) Object.DestroyImmediate(_permanentBuff);
        }

        [Test]
        public void BuffLifetimeProvider_TracksFiniteRenewalAndExpiryAccurately()
        {
            var handler = new BuffHandler(_finiteBuff, targetStats: null);
            handler.AddStacks(1);
            var provider = new BuffLifetimeProvider(handler);

            Assert.IsTrue(provider.TryGetSnapshot(out var snap));
            Assert.IsTrue(snap.IsActive);
            Assert.IsTrue(snap.HasFiniteDuration);
            Assert.That(snap.RemainingDuration, Is.EqualTo(4f).Within(0.0001f));
            Assert.That(snap.TotalDuration, Is.EqualTo(4f).Within(0.0001f));
            int rev0 = snap.Revision;

            handler.Tick(1.5f);
            Assert.IsTrue(provider.TryGetSnapshot(out snap));
            Assert.That(snap.RemainingDuration, Is.EqualTo(2.5f).Within(0.0001f));
            Assert.That(snap.TotalDuration, Is.EqualTo(4f).Within(0.0001f));
            Assert.That(snap.Revision, Is.EqualTo(rev0));

            handler.ApplyDurationPolicy(new BuffGrantDurationSpec(3f, BuffDurationPolicy.Extend), hasExisting: true);
            Assert.IsTrue(provider.TryGetSnapshot(out snap));
            Assert.That(snap.RemainingDuration, Is.EqualTo(5.5f).Within(0.0001f));
            Assert.That(snap.TotalDuration, Is.EqualTo(7f).Within(0.0001f));
            Assert.That(snap.Revision, Is.EqualTo(rev0 + 1));

            handler.ForceExpire();
            Assert.IsFalse(provider.TryGetSnapshot(out snap));
            Assert.IsFalse(snap.IsActive);
        }

        [Test]
        public void BuffLifetimeProvider_ReportsInfiniteAndSequentialStackExpiry()
        {
            var permHandler = new BuffHandler(_permanentBuff, targetStats: null);
            permHandler.AddStacks(1);
            var permProvider = new BuffLifetimeProvider(permHandler);
            Assert.IsTrue(permProvider.TryGetSnapshot(out var permSnap));
            Assert.IsTrue(permSnap.IsActive);
            Assert.IsFalse(permSnap.HasFiniteDuration);

            _finiteBuff.ExpireMode = BuffExpireMode.RemoveOneStack;
            var stackHandler = new BuffHandler(_finiteBuff, targetStats: null);
            stackHandler.AddStacks(3);
            stackHandler.Tick(1f);
            var stackProvider = new BuffLifetimeProvider(stackHandler);

            Assert.IsTrue(stackProvider.TryGetSnapshot(out var stackSnap));
            // 3s remaining on current stack + 2 remaining stacks * 4s = 11s
            Assert.That(stackSnap.RemainingDuration, Is.EqualTo(11f).Within(0.0001f));
            Assert.That(stackSnap.TotalDuration, Is.EqualTo(12f).Within(0.0001f));
        }

        [Test]
        public void TceStatRuleTargetAdapter_AppliesAndRevokesRulesOnDispose()
        {
            var stats = new Stats();
            var hpId = new StatId("actor.hp");
            var shieldId = new StatId("actor.shield");
            var hp = stats.GetOrCreateAndInit<CurrentStat>(hpId, s => s.InitCurrent(100f, 50f, false));
            var shield = stats.GetOrCreateAndInit<CurrentStat>(shieldId, s => s.InitCurrent(100f, 0f, false));

            using var adapter = new TceStatRuleTargetAdapter(stats);
            using var lockGrants = new TceStatRuleGrants();
            using var redirectGrants = new TceStatRuleGrants();
            var lockData = new LockStatCurrentEffectData
            {
                Stat = hpId.Value,
                Mode = TceStatCurrentLockMode.UpperBound,
                Value = 40f,
                AllowZero = true
            };
            var redirectData = new RedirectStatGainEffectData
            {
                From = hpId.Value,
                To = shieldId.Value,
                Channel = TceStatGainChannel.Current,
                CurrentDirection = TceStatTransferDirection.Increase,
                CurrentGainFilter = TceStatCurrentGainFilter.AllWrites,
                Ratio = 0.5f
            };

            lockGrants.Apply(adapter, target => lockData.Apply(target));
            redirectGrants.Apply(adapter, target => redirectData.Apply(target));

            Assert.That(hp.CurrentValue, Is.EqualTo(40f).Within(0.001f));
            hp.IncreaseCurrent(20f);
            Assert.That(shield.CurrentValue, Is.EqualTo(10f).Within(0.001f));

            // Disposing adapter fires StatRulesEnded and revokes all active stat rules cleanly, idempotently.
            adapter.Dispose();
            adapter.Dispose();

            hp.SetCurrent(80f);
            Assert.That(hp.CurrentValue, Is.EqualTo(80f).Within(0.001f));
            Assert.IsNull(adapter.LockCurrent(hpId.Value, 10f, true));
        }

        [Test]
        public void BuffLifetimeProvider_RemoveOneStackOverflow_ClampsCleanlyToFloatMaxValue()
        {
            _finiteBuff.ExpireMode = BuffExpireMode.RemoveOneStack;
            _finiteBuff.Duration = float.MaxValue;
            _finiteBuff.MaxStacks = 3;

            var handler = new BuffHandler(_finiteBuff, targetStats: null);
            handler.AddStacks(2);
            var provider = new BuffLifetimeProvider(handler);

            Assert.IsTrue(provider.TryGetSnapshot(out var snap));
            Assert.That(snap.RemainingDuration, Is.EqualTo(float.MaxValue));
            Assert.That(snap.TotalDuration, Is.EqualTo(float.MaxValue));
        }

        [Test]
        public void TceStatRuleTargetAdapter_Dispose_StillRevokesSubsequentGrantsWhenEarlierListenerThrows()
        {
            var stats = new Stats();
            var hpId = new StatId("actor.hp");
            var hp = stats.GetOrCreateAndInit<CurrentStat>(hpId, s => s.InitCurrent(100f, 50f, false));

            var adapter = new TceStatRuleTargetAdapter(stats);
            adapter.StatRulesEnded += () => throw new System.InvalidOperationException("Boom");

            using var lockGrants = new TceStatRuleGrants();
            var lockData = new LockStatCurrentEffectData
            {
                Stat = hpId.Value,
                Mode = TceStatCurrentLockMode.UpperBound,
                Value = 30f,
                AllowZero = true
            };
            lockGrants.Apply(adapter, target => lockData.Apply(target));
            Assert.That(hp.CurrentValue, Is.EqualTo(30f).Within(0.001f));

            Assert.Throws<System.InvalidOperationException>(() => adapter.Dispose());

            // Despite the earlier throwing listener, lockGrants MUST have released its stat rule.
            hp.SetCurrent(85f);
            Assert.That(hp.CurrentValue, Is.EqualTo(85f).Within(0.001f));
        }
    }
}
#endif
