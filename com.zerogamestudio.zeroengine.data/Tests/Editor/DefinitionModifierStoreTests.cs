using System;
using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.StatSystem;
using ZeroEngine.StatSystem.Core;

namespace ZeroEngine.Tests.Data
{
    public class DefinitionModifierStoreTests
    {
        private enum TestBuffStat
        {
            Damage,
            DamageIncreasePerTick,
            Haste
        }

        [Test]
        public void DefinitionModifierScope_MultiExecution_CleansAllAppliedStacksWithoutCrossRunLeak()
        {
            var registry = new DefinitionModifierRegistry<string, TestBuffStat>();
            var damageIncreaseStat = new Stat(0f);
            registry.RegisterStat("Poison", TestBuffStat.DamageIncreasePerTick, damageIncreaseStat, 0f);

            var sharedOwner = new object();
            var scope = new DefinitionModifierScope();

            // Simulate 235 kill-triggered executions (like Poison_11 + Poison_27 over a full run).
            for (int i = 0; i < 235; i++)
            {
                var lease = registry.Apply(
                    "Poison",
                    TestBuffStat.DamageIncreasePerTick,
                    new[] { new StatModifier(1f, StatModType.Flat) },
                    sharedOwner);
                scope.Track(lease);
            }

            Assert.That(scope.Count, Is.EqualTo(235));
            Assert.That(damageIncreaseStat.Value, Is.EqualTo(235f).Within(1e-4f));
            Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.DamageIncreasePerTick), Is.EqualTo(235f).Within(1e-4f));

            // Removing the ability cleans EVERY applied stack deterministically and idempotently.
            int released = scope.ReleaseAll();
            Assert.That(released, Is.EqualTo(235));
            Assert.That(scope.Count, Is.EqualTo(0));
            Assert.That(damageIncreaseStat.Value, Is.EqualTo(0f).Within(1e-4f));
            Assert.That(registry.ActiveDefinitionModifierCount, Is.EqualTo(0));
            Assert.That(scope.ReleaseAll(), Is.EqualTo(0));
        }

        [Test]
        public void DefinitionModifierScope_ZeroExecutionsAndSiblingInstances_NeverCollide()
        {
            var registry = new DefinitionModifierRegistry<string, TestBuffStat>();
            var sharedAbilityDefinition = new object();

            var activeScope = new DefinitionModifierScope();
            var unusedSiblingScope = new DefinitionModifierScope();

            activeScope.Track(registry.Apply(
                "Poison",
                TestBuffStat.Damage,
                new[] { new StatModifier(15f, StatModType.Flat) },
                sharedAbilityDefinition));

            // Unused sibling removes 0 modifiers and leaves active sibling intact.
            Assert.That(unusedSiblingScope.ReleaseAll(), Is.EqualTo(0));
            Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.Damage, 5f), Is.EqualTo(20f).Within(1e-4f));

            // Active sibling cleanup removes only its own grant.
            activeScope.Dispose();
            Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.Damage, 5f), Is.EqualTo(5f).Within(1e-4f));
            Assert.That(registry.ActiveDefinitionModifierCount, Is.EqualTo(0));
        }

        [Test]
        public void DefinitionModifierRegistry_UnregisteredStat_FallsBackToStoreEvaluation()
        {
            var registry = new DefinitionModifierRegistry<string, TestBuffStat>();

            // Poison registers Damage only; Haste is NOT in RegisteredStats.
            var damageStat = new Stat(5f);
            registry.RegisterStat("Poison", TestBuffStat.Damage, damageStat, 5f);

            using (var scope = new DefinitionModifierScope())
            {
                scope.Track(registry.Apply(
                    "Poison",
                    TestBuffStat.Haste,
                    new[] { new StatModifier(0.2f, StatModType.Flat) }));
                scope.Track(registry.ApplyGlobal(
                    TestBuffStat.Haste,
                    new[] { new StatModifier(0.15f, StatModType.Flat) }));

                Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.Haste), Is.EqualTo(0.35f).Within(1e-4f));
                Assert.That(registry.GetModifiedValue("Burn", TestBuffStat.Haste), Is.EqualTo(0.15f).Within(1e-4f));
            }

            Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.Haste), Is.EqualTo(0f).Within(1e-4f));
            Assert.That(registry.ActiveDefinitionModifierCount, Is.EqualTo(0));
            Assert.That(registry.ActiveGlobalModifierCount, Is.EqualTo(0));
        }

        [Test]
        public void DefinitionModifierScope_ReleasesRemainingLeasesEvenWhenOneThrows()
        {
            var order = new List<int>();
            var scope = new DefinitionModifierScope();
            scope.Track(() => order.Add(1));
            scope.Track(() =>
            {
                order.Add(2);
                throw new InvalidOperationException("boom");
            });
            scope.Track(() => order.Add(3));

            Assert.Throws<InvalidOperationException>(() => scope.ReleaseAll());
            Assert.That(order, Is.EqualTo(new[] { 3, 2, 1 }));
            // Failed callback (2) is retained for retry so a second Dispose/ReleaseAll does not leak it.
            Assert.That(scope.Count, Is.EqualTo(1));
        }

        [Test]
        public void DefinitionModifierRegistry_17SameOrderFloatParity_AndMutableSourceRevocation()
        {
            var registry = new DefinitionModifierRegistry<string, TestBuffStat>();
            var liveStat = new Stat(0f);
            registry.RegisterStat("Parity17", TestBuffStat.Damage, liveStat, 0f);

            var mods = new List<StatModifier>
            {
                new StatModifier(1e8f, StatModType.Flat, 0),
                new StatModifier(-1e8f, StatModType.Flat, 0),
                new StatModifier(1f, StatModType.Flat, 0),
            };
            for (int i = 0; i < 14; i++)
                mods.Add(new StatModifier(0f, StatModType.Flat, 0));

            using (var lease = registry.Apply("Parity17", TestBuffStat.Damage, mods))
            {
                // Live Stat and fallback evaluation match bit-for-bit even with 17 equal-Order float modifiers.
                Assert.That(liveStat.Value, Is.EqualTo(1f));
                Assert.That(registry.EvaluateValue("Parity17", TestBuffStat.Damage, 0f), Is.EqualTo(liveStat.Value));

                // Mutating live clone's Source must NOT prevent lease disposal from removing the grant.
                liveStat.GetModifiers()[0].Source = "tampered-source";
            }

            Assert.That(liveStat.GetModifiers().Count, Is.EqualTo(0));
            Assert.That(liveStat.Value, Is.EqualTo(0f));
        }

        [Test]
        public void DefinitionModifierRegistry_ValueTypeKeyZero_CustomStatComparer_Rebind_AndInstanceIsolation()
        {
            // 1. Value-type key 0 must stay distinct from ApplyGlobal.
            var intRegistry = new DefinitionModifierRegistry<int, TestBuffStat>();
            using (var def0 = intRegistry.Apply(0, TestBuffStat.Damage, new[] { new StatModifier(10f, StatModType.Flat) }))
            using (var global = intRegistry.ApplyGlobal(TestBuffStat.Damage, new[] { new StatModifier(3f, StatModType.Flat) }))
            {
                Assert.That(intRegistry.GetModifiedValue(0, TestBuffStat.Damage, 0f), Is.EqualTo(13f).Within(1e-4f));
                Assert.That(intRegistry.GetModifiedValue(1, TestBuffStat.Damage, 0f), Is.EqualTo(3f).Within(1e-4f));
            }

            // 2. Custom case-insensitive statTypeComparer syncs and revokes cleanly across "HP" vs "hp".
            var ciRegistry = new DefinitionModifierRegistry<string, string>(
                keyComparer: StringComparer.Ordinal,
                statTypeComparer: StringComparer.OrdinalIgnoreCase);
            var stat = new Stat(10f);
            Assert.That(stat.Value, Is.EqualTo(10f)); // Prime cache.
            ciRegistry.RegisterStat("Hero", "hp", stat, 20f);
            Assert.That(stat.Value, Is.EqualTo(20f).Within(1e-4f)); // Base change must invalidate cache even with 0 modifiers.

            var grant = ciRegistry.ApplyGlobal("HP", new[] { new StatModifier(5f, StatModType.Flat) });
            Assert.That(stat.Value, Is.EqualTo(25f).Within(1e-4f));
            grant.Dispose();
            Assert.That(stat.Value, Is.EqualTo(20f).Within(1e-4f));

            // 3. Re-binding same Stat to another key detaches it from the prior key.
            var statShared = new Stat(0f);
            ciRegistry.RegisterStat("A", "HP", statShared, 1f);
            ciRegistry.RegisterStat("B", "HP", statShared, 2f);
            using (ciRegistry.Apply("A", "HP", new[] { new StatModifier(99f, StatModType.Flat) }))
            {
                Assert.That(statShared.Value, Is.EqualTo(2f).Within(1e-4f));
            }

            // 4. Mutating one registered Stat's modifier must not corrupt sibling Stats or fallback evaluation.
            var stat1 = new Stat(10f);
            var stat2 = new Stat(10f);
            ciRegistry.RegisterStat("Boss", "HP", stat1, 10f);
            ciRegistry.RegisterStat("Boss", "HP", stat2, 10f);
            using (ciRegistry.Apply("Boss", "HP", new[] { new StatModifier(5f, StatModType.Flat) }))
            {
                stat1.GetModifiers()[0].Value = 999f;
                stat1.NotifyModifiersChanged();
                Assert.That(stat2.Value, Is.EqualTo(15f).Within(1e-4f));
                Assert.That(ciRegistry.EvaluateValue("Boss", "HP", 10f), Is.EqualTo(15f).Within(1e-4f));
            }
        }

        [Test]
        public void DefinitionStatModifierStore_GrantIdentityIsolatesReappliedModifierAndPreservesOrderParity()
        {
            var registry = new DefinitionModifierRegistry<string, TestBuffStat>();
            var reusable = new StatModifier(10f, StatModType.Flat);
            var leaseA = registry.Apply("Poison", TestBuffStat.Damage, new[] { reusable });
            registry.Clear();
            var leaseB = registry.Apply("Poison", TestBuffStat.Damage, new[] { reusable });

            // Stale leaseA disposal must NOT remove leaseB even though the same modifier instance was passed.
            leaseA.Dispose();
            Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.Damage, 0f), Is.EqualTo(10f).Within(1e-4f));
            leaseB.Dispose();
            Assert.That(registry.GetModifiedValue("Poison", TestBuffStat.Damage, 0f), Is.EqualTo(0f).Within(1e-4f));

            // Equal-order float evaluation parity between live Stat and unregistered fallback.
            var liveStat = new Stat(0f);
            registry.RegisterStat("Live", TestBuffStat.Damage, liveStat, 0f);
            using (registry.ApplyGlobal(TestBuffStat.Damage, new[] { new StatModifier(1f, StatModType.Flat, 0) }))
            using (registry.Apply("Live", TestBuffStat.Damage, new[]
            {
                new StatModifier(1e8f, StatModType.Flat, 0),
                new StatModifier(-1e8f, StatModType.Flat, 0)
            }))
            {
                float fallback = registry.EvaluateValue("Live", TestBuffStat.Damage, 0f);
                Assert.That(fallback, Is.EqualTo(liveStat.Value));
            }
        }

        private sealed class ThrowingStatComparer : IEqualityComparer<string>
        {
            public bool ShouldThrow;
            public int ThrowAfterCalls = int.MaxValue;
            private int _calls;

            public void ResetCalls() => _calls = 0;

            public bool Equals(string x, string y)
            {
                MaybeThrow();
                return StringComparer.Ordinal.Equals(x, y);
            }

            public int GetHashCode(string obj)
            {
                MaybeThrow();
                return StringComparer.Ordinal.GetHashCode(obj);
            }

            private void MaybeThrow()
            {
                _calls++;
                if (ShouldThrow || _calls > ThrowAfterCalls)
                    throw new InvalidOperationException("comparer boom");
            }
        }

        private sealed class SimpleMod
        {
            public float Value;
            public object Source;
            public Action OnReadValue;
        }

        private struct SimpleModAdapter : IStatModifierAdapter<SimpleMod, object>
        {
            public ModifierKind Kind(SimpleMod m) => ModifierKind.Flat;
            public float Value(SimpleMod m) { m.OnReadValue?.Invoke(); return m.Value; }
            public int Order(SimpleMod m) => 0;
            public int TypeId(SimpleMod m) => 100;
            public object Source(SimpleMod m) => m.Source;
            public bool Matches(SimpleMod existing, SimpleMod requested, object source) => ReferenceEquals(existing, requested);
        }

        private sealed class HookedStat : Stat
        {
            public Action<StatModifier> OnRemovedHook;
            public Action<StatModifier> AfterAddHook;
            public Func<StatModifier, bool> CustomRemoveHook;

            public HookedStat(float baseValue) : base(baseValue) { }
            protected override Action<StatModifier> ModifierRemoved => OnRemovedHook;

            public override void AddModifier(StatModifier mod)
            {
                base.AddModifier(mod);
                AfterAddHook?.Invoke(mod);
            }

            public override bool RemoveModifier(StatModifier mod)
            {
                if (CustomRemoveHook != null)
                    return CustomRemoveHook(mod);
                return base.RemoveModifier(mod);
            }
        }

        [Test]
        public void DefinitionModifierScope_RetryPreservesLifoOrder_AndDisposedTrackRetainsFailedCallback()
        {
            var calls = new List<string>();
            bool failA = true, failB = true;
            var scope = new DefinitionModifierScope();
            scope.Track(() => { calls.Add("A"); if (failA) throw new InvalidOperationException("A"); });
            scope.Track(() => { calls.Add("B"); if (failB) throw new InvalidOperationException("B"); });

            Assert.Throws<AggregateException>(() => scope.ReleaseAll());
            Assert.That(calls, Is.EqualTo(new[] { "B", "A" }));
            Assert.That(scope.Count, Is.EqualTo(2));

            calls.Clear();
            failA = false;
            failB = false;
            Assert.That(scope.ReleaseAll(), Is.EqualTo(2));
            Assert.That(calls, Is.EqualTo(new[] { "B", "A" }));

            scope.Dispose();
            bool failLate = true;
            int lateAttempts = 0;
            Assert.Throws<InvalidOperationException>(() => scope.Track(() =>
            {
                lateAttempts++;
                if (failLate) throw new InvalidOperationException("late");
            }));
            Assert.That(scope.Count, Is.EqualTo(1));
            failLate = false;
            scope.Dispose();
            Assert.That(lateAttempts, Is.EqualTo(2));
            Assert.That(scope.Count, Is.EqualTo(0));
        }

        [Test]
        public void DefinitionStatModifierStore_AtomicComparerFailures_AndCrossInstanceScratchIsolation()
        {
            // 1. Throwing statTypeComparer during AddDefinitionInternal leaves zero empty keys.
            var statCmp = new ThrowingStatComparer { ShouldThrow = true };
            var throwingStore = new DefinitionStatModifierStore<string, string, SimpleMod, object, SimpleModAdapter>(
                statTypeComparer: statCmp);
            Assert.Throws<InvalidOperationException>(() =>
                throwingStore.Apply("Poison", "DMG", new[] { new SimpleMod { Value = 5f, Source = "S1" } }));
            Assert.That(throwingStore.DefinitionKeyCount, Is.EqualTo(0));

            // 2. Throwing statTypeComparer during RemoveBySource leaves both global & definition untouched.
            statCmp.ShouldThrow = false;
            throwingStore.ApplyGlobal("DMG", new[]
            {
                new SimpleMod { Value = 10f, Source = "S1" },
                new SimpleMod { Value = 2f, Source = "S2" }
            });
            throwingStore.Apply("Poison", "DMG", new[]
            {
                new SimpleMod { Value = 5f, Source = "S1" },
                new SimpleMod { Value = 3f, Source = "S2" }
            });
            statCmp.ResetCalls();
            statCmp.ThrowAfterCalls = 1; // Let nextGlobals insert "DMG", then throw while rebuilding nextDefs.
            Assert.Throws<InvalidOperationException>(() => throwingStore.RemoveBySource("S1"));
            statCmp.ThrowAfterCalls = int.MaxValue;
            Assert.That(throwingStore.ActiveGlobalModifierCount, Is.EqualTo(2));
            Assert.That(throwingStore.ActiveDefinitionModifierCount, Is.EqualTo(2));

            // 3. Cross-instance nested reuse of the same caller scratch isolates both Ordered and Grouped evaluations.
            var storeA = new DefinitionStatModifierStore<string, string, SimpleMod, object, SimpleModAdapter>();
            var storeB = new DefinitionStatModifierStore<string, string, SimpleMod, object, SimpleModAdapter>();
            var sharedScratch = new List<SimpleMod>();
            float nestedOrdered = 0f, nestedGrouped = 0f;
            bool recurseOrdered = false, recurseGrouped = false;

            storeB.Apply("B", "DMG", new[] { new SimpleMod { Value = 1f } });
            storeA.Apply("A", "DMG", new[]
            {
                new SimpleMod
                {
                    Value = 1f,
                    OnReadValue = () =>
                    {
                        if (recurseOrdered) { recurseOrdered = false; nestedOrdered = storeB.EvaluateOrdered("B", "DMG", 0f, scratch: sharedScratch); }
                        if (recurseGrouped) { recurseGrouped = false; nestedGrouped = storeB.EvaluateGrouped("B", "DMG", 0f, scratch: sharedScratch); }
                    }
                },
                new SimpleMod { Value = 2f }
            });

            recurseOrdered = true;
            Assert.That(storeA.EvaluateOrdered("A", "DMG", 0f, scratch: sharedScratch), Is.EqualTo(3f).Within(1e-4f));
            Assert.That(nestedOrdered, Is.EqualTo(1f).Within(1e-4f));

            recurseGrouped = true;
            Assert.That(storeA.EvaluateGrouped("A", "DMG", 0f, scratch: sharedScratch), Is.EqualTo(3f).Within(1e-4f));
            Assert.That(nestedGrouped, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void DefinitionModifierRegistry_RebindRollback_ClearReRegistration_AndRevokeExceptionRetry()
        {
            // 1. Rebind failure during ClearModifiers preserves live BaseValue (16) and RegistrationList Latest order (20).
            var registry = new DefinitionModifierRegistry<string, TestBuffStat>();
            var statA = new HookedStat(10f);
            var statB = new HookedStat(19f);
            registry.RegisterStat("A", TestBuffStat.Damage, statA, 10f);
            registry.RegisterStat("A", TestBuffStat.Damage, statB, 19f);
            var grantA = registry.Apply("A", TestBuffStat.Damage, new[] { new StatModifier(1f, StatModType.Flat) });

            statA.BaseValue = 15f;
            statA.NotifyModifiersChanged();
            Assert.That(statA.Value, Is.EqualTo(16f).Within(1e-4f));
            Assert.That(registry.GetModifiedValue("A", TestBuffStat.Damage), Is.EqualTo(20f).Within(1e-4f));

            bool throwOnRemove = true;
            statA.OnRemovedHook = _ =>
            {
                if (throwOnRemove)
                {
                    throwOnRemove = false;
                    registry.RegisterStat("C", TestBuffStat.Damage, statA, 99f); // Re-entrant throw inside ClearModifiers.
                }
            };
            Assert.Throws<InvalidOperationException>(() => registry.RegisterStat("B", TestBuffStat.Damage, statA, 50f));
            Assert.That(statA.Value, Is.EqualTo(16f).Within(1e-4f));
            Assert.That(registry.GetModifiedValue("A", TestBuffStat.Damage), Is.EqualTo(20f).Within(1e-4f));
            grantA.Dispose();

            // 2. Cross-instance Clear() skips a sibling stat re-registered inside an earlier ModifierRemoved callback.
            var clearReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var s1 = new HookedStat(10f);
            var s2 = new HookedStat(10f);
            clearReg.RegisterStat("K", TestBuffStat.Damage, s1, 10f);
            clearReg.RegisterStat("K", TestBuffStat.Damage, s2, 10f);
            clearReg.Apply("K", TestBuffStat.Damage, new[] { new StatModifier(2f, StatModType.Flat) });
            s1.OnRemovedHook = _ =>
            {
                clearReg.RegisterStat("K", TestBuffStat.Damage, s2, 10f);
                clearReg.Apply("K", TestBuffStat.Damage, new[] { new StatModifier(5f, StatModType.Flat) });
            };
            clearReg.Clear();
            Assert.That(s2.Value, Is.EqualTo(15f).Within(1e-4f));
            Assert.That(clearReg.GetModifiedValue("K", TestBuffStat.Damage), Is.EqualTo(15f).Within(1e-4f));

            // 3. AddModifier throw after insertion rolls back cleanly; RemoveModifier throw revokes others & retries cleanly.
            var excReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var badAddStat = new HookedStat(10f)
            {
                AfterAddHook = _ => throw new InvalidOperationException("add boom")
            };
            excReg.RegisterStat("X", TestBuffStat.Damage, badAddStat, 10f);
            Assert.Throws<InvalidOperationException>(() =>
                excReg.Apply("X", TestBuffStat.Damage, new[] { new StatModifier(5f, StatModType.Flat) }));
            Assert.That(badAddStat.ModifierCount, Is.EqualTo(0));
            Assert.That(excReg.ActiveDefinitionModifierCount, Is.EqualTo(0));

            var revStat1 = new HookedStat(10f);
            var revStat2 = new HookedStat(10f);
            excReg.RegisterStat("Y", TestBuffStat.Damage, revStat1, 10f);
            excReg.RegisterStat("Y", TestBuffStat.Damage, revStat2, 10f);
            var lease = excReg.Apply("Y", TestBuffStat.Damage, new[] { new StatModifier(4f, StatModType.Flat) });
            bool failRev2 = true;
            revStat2.CustomRemoveHook = m =>
            {
                if (failRev2)
                {
                    failRev2 = false;
                    throw new InvalidOperationException("remove boom");
                }
                revStat2.CustomRemoveHook = null;
                return revStat2.RemoveModifier(m);
            };
            Assert.Throws<InvalidOperationException>(() => lease.Dispose());
            // revStat1 was already revoked despite revStat2 throwing; retrying Dispose revokes revStat2 cleanly.
            Assert.That(revStat1.ModifierCount, Is.EqualTo(0));
            Assert.That(revStat2.ModifierCount, Is.EqualTo(1));
            lease.Dispose();
            Assert.That(revStat2.ModifierCount, Is.EqualTo(0));

            // 4. Sole prior stat rebind failure after callback registers newer stat must NOT hijack Latest.
            var soleReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var soleA = new HookedStat(15f);
            var newerB = new HookedStat(19f);
            soleReg.RegisterStat("S", TestBuffStat.Damage, soleA, 15f);
            soleReg.Apply("S", TestBuffStat.Damage, new[] { new StatModifier(1f, StatModType.Flat) });
            bool injectNewerOnce = true;
            soleA.OnRemovedHook = _ =>
            {
                if (injectNewerOnce)
                {
                    injectNewerOnce = false;
                    soleReg.RegisterStat("S", TestBuffStat.Damage, newerB, 19f);
                    throw new InvalidOperationException("sole rebind boom");
                }
            };
            Assert.Throws<InvalidOperationException>(() => soleReg.RegisterStat("Other", TestBuffStat.Damage, soleA, 50f));
            Assert.That(soleA.Value, Is.EqualTo(16f).Within(1e-4f));
            Assert.That(soleReg.GetModifiedValue("S", TestBuffStat.Damage), Is.EqualTo(20f).Within(1e-4f));

            // 5. Persistent throwing comparer during rebind rollback (enabled inside ModifierRemoved) preserves prior binding (11) with zero comparer calls.
            var cmp = new ThrowingStatComparer();
            var cmpReg = new DefinitionModifierRegistry<string, string>(statTypeComparer: cmp);
            var cmpStat = new HookedStat(10f);
            cmpReg.RegisterStat("A", "HP", cmpStat, 10f);
            cmpReg.Apply("A", "HP", new[] { new StatModifier(1f, StatModType.Flat) });
            bool faultComparerOnce = true;
            cmpStat.OnRemovedHook = _ =>
            {
                if (faultComparerOnce)
                {
                    faultComparerOnce = false;
                    cmp.ShouldThrow = true; // Stay faulted throughout rollback until RegisterStat returns.
                    throw new InvalidOperationException("mid-rebind boom");
                }
            };
            Assert.Throws<InvalidOperationException>(() => cmpReg.RegisterStat("B", "HP", cmpStat, 30f));
            cmp.ShouldThrow = false;
            Assert.That(cmpStat.Value, Is.EqualTo(11f).Within(1e-4f));
            Assert.That(cmpReg.GetModifiedValue("A", "HP"), Is.EqualTo(11f).Within(1e-4f));
            // Must NOT be permanently wedged in _statsInTransition; subsequent rebind succeeds cleanly.
            cmpReg.RegisterStat("B", "HP", cmpStat, 30f);
            Assert.That(cmpStat.Value, Is.EqualTo(30f).Within(1e-4f));

            // 6. Stat.RemoveModifier throwing in ModifierRemoved still invalidates cached Value (14 -> 10).
            var dirtyStat = new HookedStat(10f);
            var dirtyReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            dirtyReg.RegisterStat("D", TestBuffStat.Damage, dirtyStat, 10f);
            var dirtyLease = dirtyReg.Apply("D", TestBuffStat.Damage, new[] { new StatModifier(4f, StatModType.Flat) });
            Assert.That(dirtyStat.Value, Is.EqualTo(14f).Within(1e-4f)); // Prime cache.
            bool throwOnceOnRemoved = true;
            dirtyStat.OnRemovedHook = _ =>
            {
                if (throwOnceOnRemoved)
                {
                    throwOnceOnRemoved = false;
                    throw new InvalidOperationException("removed callback boom");
                }
            };
            Assert.Throws<InvalidOperationException>(() => dirtyLease.Dispose());
            Assert.That(dirtyStat.ModifierCount, Is.EqualTo(0));
            Assert.That(dirtyStat.Value, Is.EqualTo(10f).Within(1e-4f));
            dirtyLease.Dispose();
            Assert.That(dirtyStat.Value, Is.EqualTo(10f).Within(1e-4f));

            // 7. Apply failure + rollback storeLease.Dispose comparer fault still revokes live clones AND drains store on recovery.
            var applyCmp = new ThrowingStatComparer();
            var applyFaultReg = new DefinitionModifierRegistry<string, string>(statTypeComparer: applyCmp);
            var applyFaultStat = new HookedStat(10f)
            {
                AfterAddHook = _ =>
                {
                    applyCmp.ShouldThrow = true; // Causes storeLease.Dispose() in catch to throw.
                    throw new InvalidOperationException("add fail with broken comparer");
                }
            };
            applyFaultReg.RegisterStat("AF", "HP", applyFaultStat, 10f);
            Assert.Throws<InvalidOperationException>(() =>
                applyFaultReg.Apply("AF", "HP", new[] { new StatModifier(5f, StatModType.Flat) }));
            // Live clone already revoked immediately despite storeLease.Dispose throwing.
            Assert.That(applyFaultStat.ModifierCount, Is.EqualTo(0));
            Assert.That(applyFaultStat.Value, Is.EqualTo(10f).Within(1e-4f));
            // Once comparer recovers, store disposal drains cleanly -> both live & fallback read 10, active count 0.
            applyCmp.ShouldThrow = false;
            Assert.That(applyFaultReg.ActiveDefinitionModifierCount, Is.EqualTo(0));
            Assert.That(applyFaultReg.GetModifiedValue("AF", "HP"), Is.EqualTo(10f).Within(1e-4f));
            Assert.That(applyFaultReg.EvaluateValue("AF", "HP", 10f), Is.EqualTo(10f).Within(1e-4f));

            // 8. Apply failure + single-shot rollback RemoveModifier failure leaves zero residual modifiers.
            var doubleFailReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            bool failRemoveOnce = true;
            var doubleFailStat = new HookedStat(10f)
            {
                AfterAddHook = _ => throw new InvalidOperationException("add fail")
            };
            doubleFailStat.CustomRemoveHook = m =>
            {
                if (failRemoveOnce)
                {
                    failRemoveOnce = false;
                    throw new InvalidOperationException("rollback remove fail once");
                }
                doubleFailStat.CustomRemoveHook = null;
                return doubleFailStat.RemoveModifier(m);
            };
            doubleFailReg.RegisterStat("DF", TestBuffStat.Damage, doubleFailStat, 10f);
            Assert.Throws<InvalidOperationException>(() =>
                doubleFailReg.Apply("DF", TestBuffStat.Damage, new[] { new StatModifier(5f, StatModType.Flat) }));
            Assert.That(doubleFailStat.ModifierCount, Is.EqualTo(0));
            Assert.That(doubleFailStat.Value, Is.EqualTo(10f).Within(1e-4f));

            // 9. Pinned prior bucket survives sibling UnregisterStat during rebind callback + comparer fault -> rollback stays wired & receives future +4.
            var pinCmp = new ThrowingStatComparer();
            var pinReg = new DefinitionModifierRegistry<string, string>(statTypeComparer: pinCmp);
            var pinA = new HookedStat(10f);
            var pinOther = new HookedStat(10f);
            pinReg.RegisterStat("A", "HP", pinA, 10f);
            pinReg.RegisterStat("A", "HP", pinOther, 10f);
            pinReg.Apply("A", "HP", new[] { new StatModifier(1f, StatModType.Flat) });
            bool pinHookOnce = true;
            pinA.OnRemovedHook = _ =>
            {
                if (pinHookOnce)
                {
                    pinHookOnce = false;
                    pinReg.UnregisterStat("A", "HP", pinOther); // Attempts to prune last remaining sibling in prior bucket.
                    pinCmp.ShouldThrow = true;
                    throw new InvalidOperationException("pin rollback boom");
                }
            };
            Assert.Throws<InvalidOperationException>(() => pinReg.RegisterStat("B", "HP", pinA, 50f));
            pinCmp.ShouldThrow = false;
            Assert.That(pinA.Value, Is.EqualTo(11f).Within(1e-4f));
            Assert.That(pinReg.GetModifiedValue("A", "HP"), Is.EqualTo(11f).Within(1e-4f));
            pinReg.Apply("A", "HP", new[] { new StatModifier(4f, StatModType.Flat) });
            Assert.That(pinA.Value, Is.EqualTo(15f).Within(1e-4f));

            // 10. Callback disposing old grant + adding new grant (same _activeGrants.Count) syncs both on commit (35) and on rollback (16).
            var swapReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var swapStat = new HookedStat(10f);
            swapReg.RegisterStat("A", TestBuffStat.Damage, swapStat, 10f);
            var oldLease = swapReg.Apply("A", TestBuffStat.Damage, new[] { new StatModifier(1f, StatModType.Flat) });
            bool swapCommitOnce = true;
            swapStat.OnRemovedHook = _ =>
            {
                if (swapCommitOnce)
                {
                    swapCommitOnce = false;
                    oldLease.Dispose();
                    swapReg.Apply("B", TestBuffStat.Damage, new[] { new StatModifier(5f, StatModType.Flat) });
                }
            };
            swapReg.RegisterStat("B", TestBuffStat.Damage, swapStat, 30f);
            Assert.That(swapStat.Value, Is.EqualTo(35f).Within(1e-4f));
            Assert.That(swapReg.GetModifiedValue("B", TestBuffStat.Damage), Is.EqualTo(35f).Within(1e-4f));

            // Rollback case with new grant on old key + comparer fault: live & store both 16.
            var rbCmp = new ThrowingStatComparer();
            var rbReg = new DefinitionModifierRegistry<string, string>(statTypeComparer: rbCmp);
            var rbStat = new HookedStat(10f);
            rbReg.RegisterStat("A", "HP", rbStat, 10f);
            rbReg.Apply("A", "HP", new[] { new StatModifier(1f, StatModType.Flat) });
            bool rbHookOnce = true;
            rbStat.OnRemovedHook = _ =>
            {
                if (rbHookOnce)
                {
                    rbHookOnce = false;
                    rbReg.Apply("A", "HP", new[] { new StatModifier(5f, StatModType.Flat) });
                    rbCmp.ShouldThrow = true;
                    throw new InvalidOperationException("rb grant boom");
                }
            };
            Assert.Throws<InvalidOperationException>(() => rbReg.RegisterStat("B", "HP", rbStat, 50f));
            rbCmp.ShouldThrow = false;
            Assert.That(rbStat.Value, Is.EqualTo(16f).Within(1e-4f));
            Assert.That(rbReg.GetModifiedValue("A", "HP"), Is.EqualTo(16f).Within(1e-4f));

            // 11. Cross-Clear() during RegisterStat keeps PinCount balanced so next rebind still protects bucket against sibling UnregisterStat.
            var clearPinCmp = new ThrowingStatComparer();
            var clearPinReg = new DefinitionModifierRegistry<string, string>(statTypeComparer: clearPinCmp);
            var cpA = new HookedStat(10f);
            clearPinReg.RegisterStat("Old", "HP", cpA, 10f);
            clearPinReg.Apply("Old", "HP", new[] { new StatModifier(1f, StatModType.Flat) });
            bool clearOnce = true;
            cpA.OnRemovedHook = _ =>
            {
                if (clearOnce)
                {
                    clearOnce = false;
                    clearPinReg.Clear();
                }
            };
            clearPinReg.RegisterStat("A", "HP", cpA, 10f);
            // Bucket for ("A", "HP") must have PinCount == 0 (not -1). Verify next rebind + sibling unregister + comparer fault stays wired!
            var cpSibling = new HookedStat(10f);
            clearPinReg.RegisterStat("A", "HP", cpSibling, 10f);
            clearPinReg.Apply("A", "HP", new[] { new StatModifier(1f, StatModType.Flat) });
            bool failSecondRebind = true;
            cpA.OnRemovedHook = _ =>
            {
                if (failSecondRebind)
                {
                    failSecondRebind = false;
                    clearPinReg.UnregisterStat("A", "HP", cpSibling);
                    clearPinCmp.ShouldThrow = true;
                    throw new InvalidOperationException("post-clear pin boom");
                }
            };
            Assert.Throws<InvalidOperationException>(() => clearPinReg.RegisterStat("B", "HP", cpA, 50f));
            clearPinCmp.ShouldThrow = false;
            Assert.That(cpA.Value, Is.EqualTo(11f).Within(1e-4f));
            Assert.That(clearPinReg.GetModifiedValue("A", "HP"), Is.EqualTo(11f).Within(1e-4f));
            clearPinReg.Apply("A", "HP", new[] { new StatModifier(4f, StatModType.Flat) });
            Assert.That(cpA.Value, Is.EqualTo(15f).Within(1e-4f));

            // 12. AfterAddHook replacing a multi-modifier grant (dispose old + apply new) skips remaining old clones and syncs new grant cleanly.
            var midAddReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var midStat = new HookedStat(30f);
            var multiLease = midAddReg.Apply("M", TestBuffStat.Damage, new[]
            {
                new StatModifier(5f, StatModType.Flat),
                new StatModifier(10f, StatModType.Flat)
            });
            IDisposable replacementLease = null;
            bool replaceOnAdd = true;
            midStat.AfterAddHook = _ =>
            {
                if (replaceOnAdd)
                {
                    replaceOnAdd = false;
                    multiLease.Dispose();
                    replacementLease = midAddReg.Apply("M", TestBuffStat.Damage, new[] { new StatModifier(7f, StatModType.Flat) });
                }
            };
            midAddReg.RegisterStat("M", TestBuffStat.Damage, midStat, 30f);
            Assert.That(midStat.Value, Is.EqualTo(37f).Within(1e-4f));
            Assert.That(midAddReg.GetModifiedValue("M", TestBuffStat.Damage), Is.EqualTo(37f).Within(1e-4f));
            replacementLease.Dispose();
            Assert.That(midStat.ModifierCount, Is.EqualTo(0));
            Assert.That(midStat.Value, Is.EqualTo(30f).Within(1e-4f));

            // 13. AfterAddHook calling Clear() + applying +7 revokes prior-epoch [+5,+10] clone immediately (live 37 == store 37, 0 residuals on dispose).
            var clearMidReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var clearMidStat = new HookedStat(30f);
            clearMidReg.Apply("C", TestBuffStat.Damage, new[]
            {
                new StatModifier(5f, StatModType.Flat),
                new StatModifier(10f, StatModType.Flat)
            });
            IDisposable postClearLease = null;
            bool clearInAddOnce = true;
            clearMidStat.AfterAddHook = _ =>
            {
                if (clearInAddOnce)
                {
                    clearInAddOnce = false;
                    clearMidReg.Clear();
                    postClearLease = clearMidReg.Apply("C", TestBuffStat.Damage, new[] { new StatModifier(7f, StatModType.Flat) });
                }
            };
            clearMidReg.RegisterStat("C", TestBuffStat.Damage, clearMidStat, 30f);
            Assert.That(clearMidStat.Value, Is.EqualTo(37f).Within(1e-4f));
            Assert.That(clearMidReg.GetModifiedValue("C", TestBuffStat.Damage), Is.EqualTo(37f).Within(1e-4f));
            postClearLease.Dispose();
            Assert.That(clearMidStat.ModifierCount, Is.EqualTo(0));
            Assert.That(clearMidStat.Value, Is.EqualTo(30f).Within(1e-4f));

            // 14. Clear() triggered during rollback grant re-attachment must NOT resurrect stat into detached pinnedPrior bucket.
            var rbClearReg = new DefinitionModifierRegistry<string, TestBuffStat>();
            var rbClearStat = new HookedStat(10f);
            rbClearReg.RegisterStat("A", TestBuffStat.Damage, rbClearStat, 10f);
            rbClearReg.Apply("A", TestBuffStat.Damage, new[] { new StatModifier(5f, StatModType.Flat) });
            bool throwOnRemoveForRbClear = true;
            bool clearDuringRollbackAdd = false;
            rbClearStat.OnRemovedHook = _ =>
            {
                if (throwOnRemoveForRbClear)
                {
                    throwOnRemoveForRbClear = false;
                    clearDuringRollbackAdd = true;
                    throw new InvalidOperationException("trigger rollback");
                }
            };
            rbClearStat.AfterAddHook = _ =>
            {
                if (clearDuringRollbackAdd)
                {
                    clearDuringRollbackAdd = false;
                    rbClearReg.Clear();
                }
            };
            Assert.Throws<InvalidOperationException>(() => rbClearReg.RegisterStat("B", TestBuffStat.Damage, rbClearStat, 50f));
            Assert.That(rbClearStat.ModifierCount, Is.EqualTo(0));
            Assert.That(rbClearStat.Value, Is.EqualTo(10f).Within(1e-4f));
            // Subsequent grant on "A" must match store directly (not return stale detached stat).
            rbClearReg.Apply("A", TestBuffStat.Damage, new[] { new StatModifier(4f, StatModType.Flat) });
            Assert.That(rbClearReg.GetModifiedValue("A", TestBuffStat.Damage, 15f), Is.EqualTo(19f).Within(1e-4f));
        }
    }
}
