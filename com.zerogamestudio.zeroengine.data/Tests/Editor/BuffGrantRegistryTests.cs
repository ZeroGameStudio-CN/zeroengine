using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.BuffSystem;
using ZeroEngine.BuffSystem.Runtime;

namespace ZeroEngine.Tests.Data
{
    public sealed class BuffGrantRegistryTests
    {
        [Test]
        public void NewCycle_ClearsDefault_RetainsSourcePersistent_AndRefillsOnlySurvivingLiveCharges()
        {
            var registry = new BuffGrantRegistry<string, string>(StringComparer.Ordinal);
            var defaultLease = registry.Acquire(new BuffGrantRequest<string, string>(
                "buff.ordinary", "src.run", "owner", BuffLifecycleMode.Default, 1));
            var persistentLease = registry.Acquire(new BuffGrantRequest<string, string>(
                "buff.passive", "src.class", "owner", BuffLifecycleMode.SourcePersistent, 1));
            var chargeLease = registry.Acquire(new BuffGrantRequest<string, string>(
                "buff.revival", "src.talent", "owner", BuffLifecycleMode.ConsumableCharge, 2));

            var charge = registry.GetOrCreateChargeState("buff.revival");
            Assert.That(charge.GrantOnce("src.talent", 2, 2), Is.EqualTo(2));
            Assert.That(charge.Stacks.RemoveStacks(null, 2), Is.EqualTo(2));
            Assert.That(charge.Initialized, Is.True);
            Assert.That(charge.Stacks.TotalStacks, Is.Zero);

            // Seed a stale save-only charge owner that has no live lease.
            registry.SeedSavedSources("buff.stale_saved", "owner", new Dictionary<string, int> { ["src.old"] = 1 }, defaultStacks: 3);

            var plan = registry.Transition(BuffBoundary.NewCycle);
            Assert.That(plan.KeepSourcePersistent, Is.True);
            Assert.That(plan.ClearedAllState, Is.False);
            Assert.That(plan.CycleGeneration, Is.EqualTo(1));
            Assert.That(plan.PersistentGeneration, Is.EqualTo(0));

            Assert.That(defaultLease.IsCurrent, Is.False);
            Assert.That(defaultLease.IsActive, Is.False);
            Assert.That(registry.HasActiveOwners("buff.ordinary"), Is.False);

            Assert.That(persistentLease.IsCurrent, Is.True);
            Assert.That(persistentLease.IsActive, Is.True);
            Assert.That(registry.HasLiveOwners("buff.passive", BuffLifecycleMode.SourcePersistent), Is.True);

            Assert.That(chargeLease.IsCurrent, Is.True);
            Assert.That(registry.HasActiveOwners("buff.stale_saved"), Is.False);
            Assert.That(registry.TryGetChargeState("buff.revival", out _), Is.False);

            Assert.That(plan.ChargeRefillTargets.Count, Is.EqualTo(1));
            Assert.That(plan.ChargeRefillTargets[0].BuffKey, Is.EqualTo("buff.revival"));
            Assert.That(plan.ChargeRefillTargets[0].PrimarySource, Is.EqualTo("src.talent"));
            Assert.That(plan.ChargeRefillTargets[0].Grantor, Is.EqualTo("owner"));
            Assert.That(plan.ChargeRefillTargets[0].RequestedStacks, Is.EqualTo(2));
        }

        [Test]
        public void DuplicateAcquireWithSameInstallationKey_IsIdempotent_AndSingleDisposePreventsRefill()
        {
            var registry = new BuffGrantRegistry<string, object>(StringComparer.Ordinal);
            var scope = new object();
            int releaseCalls = 0;

            var lease1 = registry.Acquire(
                new BuffGrantRequest<string, object>("buff.revival", "src.weapon", null, BuffLifecycleMode.ConsumableCharge, 1, installationKey: scope),
                out bool isNew1,
                _ => releaseCalls++);
            var lease2 = registry.Acquire(
                new BuffGrantRequest<string, object>("buff.revival", "src.weapon", null, BuffLifecycleMode.ConsumableCharge, 2, installationKey: scope),
                out bool isNew2,
                _ => releaseCalls++);

            Assert.That(isNew1, Is.True);
            Assert.That(isNew2, Is.False);
            Assert.That(ReferenceEquals(lease1, lease2), Is.True);
            Assert.That(registry.LiveGrantCount, Is.EqualTo(1));
            Assert.That(registry.GetLiveRequestedStacks("buff.revival"), Is.EqualTo(2));

            // Single Dispose must drop ownership to 0 so NewCycle does NOT resurrect an uninstalled charge.
            lease1.Dispose();
            Assert.That(releaseCalls, Is.EqualTo(1));
            Assert.That(registry.LiveGrantCount, Is.Zero);
            Assert.That(registry.HasActiveOwners("buff.revival"), Is.False);

            // Disposing again is an idempotent no-op.
            lease2.Dispose();
            Assert.That(releaseCalls, Is.EqualTo(1));

            var plan = registry.Transition(BuffBoundary.NewCycle);
            Assert.That(plan.ChargeRefillTargets, Is.Empty);
        }

        [Test]
        public void DistinctInstallationsAndNullKeys_TrackIndependentLeases_AndCrossSourceReleasePreventsDoubleDecrement()
        {
            var registry = new BuffGrantRegistry<string, object>(StringComparer.Ordinal);
            var scopeA = new object();
            var scopeB = new object();

            var leaseA = registry.Acquire(new BuffGrantRequest<string, object>(
                "buff.revival", "src.shared", null, BuffLifecycleMode.ConsumableCharge, 1, installationKey: scopeA));
            var leaseB = registry.Acquire(new BuffGrantRequest<string, object>(
                "buff.revival", "src.shared", null, BuffLifecycleMode.ConsumableCharge, 1, installationKey: scopeB));

            Assert.That(registry.LiveGrantCount, Is.EqualTo(2));

            // Releasing via source key removes one live entry and marks its lease disposed.
            Assert.That(registry.TryReleaseBySource("buff.revival", "src.shared", null, out bool anyRemaining), Is.True);
            Assert.That(anyRemaining, Is.True);
            Assert.That(registry.LiveGrantCount, Is.EqualTo(1));
            Assert.That(leaseB.IsActive, Is.False);
            Assert.That(leaseA.IsActive, Is.True);

            // Disposing the already source-released leaseB must NOT decrement sibling leaseA.
            leaseB.Dispose();
            Assert.That(registry.LiveGrantCount, Is.EqualTo(1));
            Assert.That(leaseA.IsActive, Is.True);

            // Disposing leaseA finally drops remaining ownership to 0.
            leaseA.Dispose();
            Assert.That(registry.LiveGrantCount, Is.Zero);
            Assert.That(registry.HasActiveOwners("buff.revival"), Is.False);

            // Null installation keys also create independent counted grants.
            var null1 = registry.Acquire(new BuffGrantRequest<string, object>(
                "buff.revival", "dup", null, BuffLifecycleMode.ConsumableCharge, 1, installationKey: null));
            var null2 = registry.Acquire(new BuffGrantRequest<string, object>(
                "buff.revival", "dup", null, BuffLifecycleMode.ConsumableCharge, 1, installationKey: null));
            Assert.That(ReferenceEquals(null1, null2), Is.False);
            Assert.That(registry.LiveGrantCount, Is.EqualTo(2));
            null1.Dispose();
            Assert.That(registry.LiveGrantCount, Is.EqualTo(1));
            null2.Dispose();
            Assert.That(registry.LiveGrantCount, Is.Zero);
        }

        [Test]
        public void SeededOwnersDoNotPolluteLiveRequestedStacks_AndMultiSourceRefillPolicyIsDeterministic()
        {
            var registry = new BuffGrantRegistry<string, string>(StringComparer.Ordinal);

            // Seeded recovery owner had 5 stacks, live owner with the same source requests only 2.
            registry.SeedSavedSources("buff.revival", "saved", new Dictionary<string, int> { ["src.same"] = 1 }, defaultStacks: 5);
            var live2 = registry.Acquire(new BuffGrantRequest<string, string>(
                "buff.revival", "src.same", "live-2", BuffLifecycleMode.ConsumableCharge, 2, installationKey: "inst-2"));

            var plan = registry.Transition(BuffBoundary.NewCycle);
            Assert.That(plan.ChargeRefillTargets.Count, Is.EqualTo(1));
            Assert.That(plan.ChargeRefillTargets[0].RequestedStacks, Is.EqualTo(2),
                "Clearing seeded owners must not leave a stale seeded stack high-water mark on live grants.");
            Assert.That(plan.ChargeRefillTargets[0].Grantor, Is.EqualTo("live-2"));

            // Add a higher-stack second live grant, then remove it: surviving target must drop back to 2, not remain at 5.
            var live5 = registry.Acquire(new BuffGrantRequest<string, string>(
                "buff.revival", "src.other", "live-5", BuffLifecycleMode.ConsumableCharge, 5, installationKey: "inst-5"));

            var maxTargets = registry.CollectRefillTargets(policy: BuffRefillPolicy.MaxRequestedStacks);
            Assert.That(maxTargets[0].PrimarySource, Is.EqualTo("src.other"));
            Assert.That(maxTargets[0].RequestedStacks, Is.EqualTo(5));

            var sumTargets = registry.CollectRefillTargets(policy: BuffRefillPolicy.SumRequestedStacks);
            Assert.That(sumTargets[0].PrimarySource, Is.EqualTo("src.same"));
            Assert.That(sumTargets[0].RequestedStacks, Is.EqualTo(7));

            var firstTargets = registry.CollectRefillTargets(policy: BuffRefillPolicy.FirstLiveGrant);
            Assert.That(firstTargets[0].PrimarySource, Is.EqualTo("src.same"));
            Assert.That(firstTargets[0].RequestedStacks, Is.EqualTo(2));

            live5.Dispose();
            var afterRemove = registry.CollectRefillTargets(policy: BuffRefillPolicy.MaxRequestedStacks);
            Assert.That(afterRemove[0].PrimarySource, Is.EqualTo("src.same"));
            Assert.That(afterRemove[0].RequestedStacks, Is.EqualTo(2));
            live2.Dispose();
        }

        [Test]
        public void DualGenerations_GuardStaleDefaultAfterNewCycleOrRestore_AndGuardAllAfterHardReset()
        {
            var registry = new BuffGrantRegistry<string, object>(StringComparer.Ordinal);
            int defaultRevoked = 0;
            int persistentRevoked = 0;

            var oldDefault = registry.Acquire(
                new BuffGrantRequest<string, object>("buff.run", "src.a", null, BuffLifecycleMode.Default, 1),
                _ => defaultRevoked++);
            var persistent = registry.Acquire(
                new BuffGrantRequest<string, object>("buff.passive", "src.class", null, BuffLifecycleMode.SourcePersistent, 1),
                _ => persistentRevoked++);

            registry.Transition(BuffBoundary.NewCycle);
            oldDefault.Dispose();
            Assert.That(defaultRevoked, Is.Zero, "Stale Default lease from a prior cycle must not fire revoke callbacks.");

            registry.Transition(BuffBoundary.Restore);
            Assert.That(persistent.IsCurrent, Is.True);

            // HardReset advances both generations and makes even persistent leases stale no-ops.
            var hardPlan = registry.Transition(BuffBoundary.HardReset);
            Assert.That(hardPlan.ClearedAllState, Is.True);
            Assert.That(hardPlan.KeepSourcePersistent, Is.False);
            Assert.That(persistent.IsCurrent, Is.False);
            Assert.That(registry.LiveGrantCount, Is.Zero);

            persistent.Dispose();
            Assert.That(persistentRevoked, Is.Zero, "HardReset must invalidate persistent leases so stale dispose is a no-op.");
        }

        [Test]
        public void ExternalRetentionPredicate_PreservesRetainedChargeStateAndSeededOwnersAcrossNewCycle()
        {
            var registry = new BuffGrantRegistry<string, object>(StringComparer.Ordinal);
            registry.RestoreChargeState("buff.weekly", new BuffChargeSnapshot(
                initialized: true,
                sources: new Dictionary<string, int> { ["weekly.a"] = 1 }));
            registry.SeedSavedSources("buff.weekly", null, new Dictionary<string, int>
            {
                ["weekly.a"] = 1,
                ["weekly.b"] = 1,
            });

            registry.Acquire(new BuffGrantRequest<string, object>(
                "buff.talent", "talent.a", null, BuffLifecycleMode.ConsumableCharge, 1));
            registry.GetOrCreateChargeState("buff.talent").GrantOnce("talent.a", 1, 1);

            var plan = registry.Transition(BuffBoundary.NewCycle, isExternallyRetained: key => key == "buff.weekly");
            Assert.That(registry.TryGetChargeState("buff.weekly", out var retainedState), Is.True);
            Assert.That(retainedState.Stacks.TotalStacks, Is.EqualTo(1));
            Assert.That(registry.CloneActiveSourceCounts("buff.weekly").Count, Is.EqualTo(2));
            Assert.That(plan.ChargeRefillTargets.Select(t => t.BuffKey).ToArray(), Is.EqualTo(new[] { "buff.talent" }));
        }

        [Test]
        public void FallbackKeyMatcher_ReleasesLegacySourceKeys()
        {
            var registry = new BuffGrantRegistry<string, object>(StringComparer.Ordinal);
            registry.SeedSavedSources("buff.revival", null, new Dictionary<string, int> { ["legacy|DisplayName"] = 1 });

            var exhausted = registry.ReleaseBySourceAcrossAllBuffs(
                "legacy",
                keys => keys.FirstOrDefault(k => k.StartsWith("legacy|", StringComparison.Ordinal)));

            Assert.That(exhausted, Is.EqualTo(new[] { "buff.revival" }));
            Assert.That(registry.HasActiveOwners("buff.revival"), Is.False);
        }

        [Test]
        public void BuffReceiverFacade_SourcePersistent_SurvivesNewCycleAndRestore_RevokesOnLeaseDisposeAndHardReset()
        {
            var go = new GameObject(nameof(BuffReceiverFacade_SourcePersistent_SurvivesNewCycleAndRestore_RevokesOnLeaseDisposeAndHardReset));
            var passiveData = CreateBuff("passive.class", BuffLifecycleMode.SourcePersistent, maxStacks: 1);
            var ordinaryData = CreateBuff("ordinary.run", BuffLifecycleMode.Default, maxStacks: 3);
            try
            {
                var receiver = go.AddComponent<BuffReceiver>();
                var passiveLease = receiver.AcquireBuff(passiveData, "class.warrior", stacks: 1, installationKey: "class-slot");
                var runLease = receiver.AcquireBuff(ordinaryData, "room.buff", stacks: 2, installationKey: "room-slot");

                Assert.That(receiver.GetBuffStacks("passive.class"), Is.EqualTo(1));
                Assert.That(receiver.GetBuffStacks("ordinary.run"), Is.EqualTo(2));

                receiver.Transition(BuffBoundary.NewCycle);
                Assert.That(receiver.GetBuffStacks("ordinary.run"), Is.Zero);
                Assert.That(receiver.GetBuffStacks("passive.class"), Is.EqualTo(1));

                // Stale ordinary lease dispose cannot remove a newly applied ordinary buff in the new cycle.
                receiver.AddBuff(ordinaryData, 1);
                runLease.Dispose();
                Assert.That(receiver.GetBuffStacks("ordinary.run"), Is.EqualTo(1));

                // Restore preserves SourcePersistent in place and drops transient ordinary buffs.
                receiver.Transition(BuffBoundary.Restore);
                Assert.That(receiver.GetBuffStacks("ordinary.run"), Is.Zero);
                Assert.That(receiver.GetBuffStacks("passive.class"), Is.EqualTo(1));

                // Unequipping the class revokes the SourcePersistent buff cleanly even after NewCycle + Restore.
                passiveLease.Dispose();
                Assert.That(receiver.GetBuffStacks("passive.class"), Is.Zero);

                // HardReset clears SourcePersistent too and invalidates its lease.
                var lease2 = receiver.AcquireBuff(passiveData, "class.warrior", stacks: 1, installationKey: "class-slot");
                Assert.That(receiver.GetBuffStacks("passive.class"), Is.EqualTo(1));
                receiver.Transition(BuffBoundary.HardReset);
                Assert.That(receiver.GetBuffStacks("passive.class"), Is.Zero);
                Assert.That(lease2.IsCurrent, Is.False);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(passiveData);
                UnityEngine.Object.DestroyImmediate(ordinaryData);
            }
        }

        [Test]
        public void BuffReceiverFacade_ConsumableCharge_ExhaustedSurvivesRestore_RefillsOnNewCycleOnlyWhileLeaseAlive()
        {
            var go = new GameObject(nameof(BuffReceiverFacade_ConsumableCharge_ExhaustedSurvivesRestore_RefillsOnNewCycleOnlyWhileLeaseAlive));
            var chargeData = CreateBuff("charge.revival", BuffLifecycleMode.ConsumableCharge, maxStacks: 2);
            try
            {
                var receiver = go.AddComponent<BuffReceiver>();
                var scope = new object();

                // Duplicate AcquireBuff with same installationKey must not double-count or double-grant.
                var lease1 = receiver.AcquireBuff(chargeData, "talent.revival", stacks: 1, installationKey: scope);
                var lease2 = receiver.AcquireBuff(chargeData, "talent.revival", stacks: 1, installationKey: scope);
                Assert.That(ReferenceEquals(lease1, lease2), Is.True);
                Assert.That(receiver.GetBuffStacks("charge.revival"), Is.EqualTo(1));

                // Spend the charge to 0 -> visible handler detached, charge remains initialized at 0.
                Assert.That(receiver.TryConsumeCharge("charge.revival"), Is.True);
                Assert.That(receiver.GetBuffStacks("charge.revival"), Is.Zero);
                Assert.That(receiver.TryConsumeCharge("charge.revival"), Is.False);

                // Snapshot + Restore keeps exhausted 0-stack state.
                var snapshot = receiver.CaptureCharge("charge.revival");
                receiver.Transition(BuffBoundary.Restore);
                receiver.RestoreCharge(chargeData, snapshot);
                Assert.That(receiver.GetBuffStacks("charge.revival"), Is.Zero);

                // NewCycle refills automatically because lease1 is still alive.
                receiver.Transition(BuffBoundary.NewCycle);
                Assert.That(receiver.GetBuffStacks("charge.revival"), Is.EqualTo(1));

                // Disposing the lease once detaches the handler and prevents refilling on the next NewCycle.
                lease1.Dispose();
                Assert.That(receiver.GetBuffStacks("charge.revival"), Is.Zero);
                receiver.Transition(BuffBoundary.NewCycle);
                Assert.That(receiver.GetBuffStacks("charge.revival"), Is.Zero);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(chargeData);
            }
        }

        [Test]
        public void BuffReceiverFacade_MultiSourceAndIdempotentInstallationKey_SyncStacksCleanly()
        {
            var go = new GameObject(nameof(BuffReceiverFacade_MultiSourceAndIdempotentInstallationKey_SyncStacksCleanly));
            var auraData = CreateBuff("passive.aura", BuffLifecycleMode.SourcePersistent, maxStacks: 5);
            auraData.StackMode = BuffStackMode.Stack;
            try
            {
                var receiver = go.AddComponent<BuffReceiver>();
                var leaseA = receiver.AcquireBuff(auraData, "gear.a", stacks: 2, installationKey: "slot-a");
                receiver.AcquireBuff(auraData, "gear.a", stacks: 2, installationKey: "slot-a");
                Assert.That(receiver.GetBuffStacks("passive.aura"), Is.EqualTo(2));

                var leaseB = receiver.AcquireBuff(auraData, "gear.b", stacks: 1, installationKey: "slot-b");
                Assert.That(receiver.GetBuffStacks("passive.aura"), Is.EqualTo(3));

                leaseA.Dispose();
                Assert.That(receiver.GetBuffStacks("passive.aura"), Is.EqualTo(1));

                leaseB.Dispose();
                Assert.That(receiver.GetBuffStacks("passive.aura"), Is.Zero);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(auraData);
            }
        }

        [Test]
        public void BuffReceiverFacade_ReentrantTransitionDuringRemoveCallback_AdvancesGenerationOnlyOnce()
        {
            var go = new GameObject(nameof(BuffReceiverFacade_ReentrantTransitionDuringRemoveCallback_AdvancesGenerationOnlyOnce));
            var ordinaryData = CreateBuff("ordinary.reentrant", BuffLifecycleMode.Default, maxStacks: 1);
            try
            {
                var receiver = go.AddComponent<BuffReceiver>();
                int removeCallbacks = 0;
                receiver.OnBuffRemoved += (_, _) =>
                {
                    removeCallbacks++;
                    receiver.Transition(BuffBoundary.NewCycle);
                };
                receiver.AddBuff(ordinaryData, 1);

                int beforeGen = receiver.CycleGeneration;
                receiver.Transition(BuffBoundary.NewCycle);

                Assert.That(removeCallbacks, Is.EqualTo(1));
                Assert.That(receiver.CycleGeneration, Is.EqualTo(beforeGen + 1));
                Assert.That(receiver.GetBuffStacks("ordinary.reentrant"), Is.Zero);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                UnityEngine.Object.DestroyImmediate(ordinaryData);
            }
        }

        private static BuffData CreateBuff(string id, BuffLifecycleMode mode, int maxStacks)
        {
            var data = ScriptableObject.CreateInstance<BuffData>();
            data.BuffId = id;
            data.Duration = 0f;
            data.MaxStacks = maxStacks;
            data.LifecycleMode = mode;
            return data;
        }
    }
}
