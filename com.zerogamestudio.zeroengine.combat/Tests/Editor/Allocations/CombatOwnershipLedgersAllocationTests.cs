using System;
using NUnit.Framework;
using ZeroEngine.Combat.Core;
using ZeroEngine.Testing.Allocations;

namespace ZeroEngine.Combat.Tests
{
    [TestFixture]
    public sealed class CombatOwnershipLedgersAllocationTests
    {
        [Test]
        public void DodgeAndImmunityLedgers_SteadyStatePublishes_AllocateZero()
        {
            var dodge = new DodgeOwnershipLedger();
            var immunity = new DamageImmunityLedger();
            object tokenA = new object();
            object tokenB = new object();
            int notifications = 0;

            dodge.EffectiveDodgeChanged += _ => notifications++;
            dodge.EffectiveDodgeChanged += _ => notifications++;
            immunity.VisibleImmunityChanged += _ => notifications++;
            immunity.VisibleImmunityChanged += _ => notifications++;

            // Prime dictionary buckets and cached invocation snapshots.
            dodge.SetSource(tokenA, true);
            dodge.SetSource(tokenB, true);
            dodge.ClearSource(tokenA);
            dodge.ClearSource(tokenB);
            immunity.SetSource(tokenA, true);
            immunity.SetSource(tokenB, true);
            immunity.ClearSource(tokenA);
            immunity.ClearSource(tokenB);

            int before = notifications;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 64; i++)
                {
                    dodge.SetSource(tokenA, true);
                    dodge.ClearSource(tokenA);
                    immunity.SetSource(tokenA, true);
                    immunity.ClearSource(tokenA);
                }
            }, operations: 256, warmupIterations: 4, message: "DodgeOwnershipLedger and DamageImmunityLedger steady-state publishes must allocate 0 B.");

            Assert.That(notifications - before, Is.EqualTo(5 * 64 * 8));
        }

        [Test]
        public void SuperArmorLedger_SteadyStatePublishesAndCycleInvalidations_AllocateZero()
        {
            var ledger = new SuperArmorLedger<int>(baseline: 0);
            object permToken = new object();
            object attachedToken = new object();
            int levelEvents = 0;
            int invalidationEvents = 0;

            ledger.EffectiveLevelChanged += _ => levelEvents++;
            ledger.EffectiveLevelChanged += _ => levelEvents++;
            ledger.AttachedSourceInvalidated += _ => invalidationEvents++;
            ledger.AttachedSourceInvalidated += _ => invalidationEvents++;

            // Prime internal dictionaries, queue capacity, and cached invocation arrays.
            for (int i = 0; i < 4; i++)
            {
                ledger.SetAttachedToCurrentCycle(attachedToken, 2);
                ledger.SetSource(permToken, 3);
                ledger.ClearSource(permToken);
            }

            int beforeLevel = levelEvents;
            int beforeInv = invalidationEvents;
            AllocationAssert.Zero(() =>
            {
                for (int i = 0; i < 64; i++)
                {
                    ledger.SetAttachedToCurrentCycle(attachedToken, 2);
                    ledger.SetSource(permToken, 3);
                    ledger.ClearSource(permToken);
                }
            }, operations: 192, warmupIterations: 4, message: "SuperArmorLedger steady-state publishes and invalidations must allocate 0 B.");

            Assert.That(levelEvents - beforeLevel, Is.EqualTo(5 * 64 * 6));
            Assert.That(invalidationEvents - beforeInv, Is.EqualTo(5 * 64 * 2));
        }

        [Test]
        public void OwnershipLedgers_ReentrantSubscriberMutationAndExceptions_PreserveSnapshotSemantics()
        {
            var dodge = new DodgeOwnershipLedger();
            object token = new object();
            int secondCalls = 0;
            Action<bool> second = _ => secondCalls++;

            dodge.EffectiveDodgeChanged += _ =>
            {
                dodge.EffectiveDodgeChanged -= second;
                throw new InvalidOperationException("boom");
            };
            dodge.EffectiveDodgeChanged += second;

            // Even though the first subscriber removes 'second' and throws, 'second' must still
            // receive the snapshot notification for this publish before the exception propagates.
            Assert.Throws<InvalidOperationException>(() => dodge.SetSource(token, true));
            Assert.That(secondCalls, Is.EqualTo(1));

            // Subsequent publish observes the unsubscription cleanly.
            Assert.Throws<InvalidOperationException>(() => dodge.ClearSource(token));
            Assert.That(secondCalls, Is.EqualTo(1));
        }
    }
}
