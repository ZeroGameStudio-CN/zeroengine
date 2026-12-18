using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat;
using ZeroEngine.Entity;

namespace ZeroEngine.Combat.Tests
{
    public class DeathLifecycleCombatTests
    {
        private sealed class CountingDeathHandler : DeathHandler
        {
            public int LootTriggerCount;

            public void SimulateAwake() => Awake();
            public void SimulateDisable() => OnDisable();
            public void SimulateEnable() => OnEnable();

            protected override void TriggerLoot()
            {
                LootTriggerCount++;
            }
        }

        private sealed class ReentrantSoundDeathHandler : DeathHandler
        {
            public int LootTriggerCount;
            public int AnimationCount;
            public int RagdollCount;
            public System.Action OnPlayDeathSound;

            public void SimulateAwake() => Awake();
            public void SimulateEnable() => OnEnable();

            protected override void PlayDeathSound()
            {
                OnPlayDeathSound?.Invoke();
            }

            protected override void PlayDeathAnimation()
            {
                AnimationCount++;
                base.PlayDeathAnimation();
            }

            protected override void EnableRagdoll(DeathEventArgs args)
            {
                RagdollCount++;
                base.EnableRagdoll(args);
            }

            protected override void TriggerLoot()
            {
                LootTriggerCount++;
            }
        }

        private sealed class InterceptingHealthComponent : HealthComponent
        {
            public bool InterceptWithoutBase;

            protected override void HandleDeath(ICombatant killer, DamageResult fatalDamage)
            {
                if (InterceptWithoutBase)
                {
                    SetHealth(MaxHealth * 0.5f);
                    return;
                }
                base.HandleDeath(killer, fatalDamage);
            }
        }

        [Test]
        public void DeathHandler_DisabledPoolResetPresentation_OnBeforeDeathReset_AndDerivedHealthOverride()
        {
            // 1. Pool reset while disabled still restores Animator / Ragdoll / Collider on re-enable.
            var go = new GameObject("PooledRagdollUnit");
            try
            {
                var animator = go.AddComponent<Animator>();
                var collider = go.AddComponent<BoxCollider>();
                var rb = go.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                var health = go.AddComponent<HealthComponent>();
                var handler = go.AddComponent<CountingDeathHandler>();

                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(DeathHandler).GetField("_enableRagdoll", flags).SetValue(handler, true);
                typeof(DeathHandler).GetField("_ragdollRoot", flags).SetValue(handler, rb);
                typeof(DeathHandler).GetField("_deathBehavior", flags).SetValue(handler, DeathBehavior.DisableCollider);

                handler.SimulateAwake();
                handler.SimulateEnable();
                health.SetMaxHealth(100f, healToFull: true);

                health.TakeDamage(DamageData.True(200f));
                Assert.That(animator.enabled, Is.False);
                Assert.That(rb.isKinematic, Is.False);
                Assert.That(collider.enabled, Is.False);

                // Return to pool (disabled), reset while disabled, then re-activate.
                go.SetActive(false);
                handler.SimulateDisable();
                health.ResetForPoolReuse();
                go.SetActive(true);
                handler.SimulateEnable();

                Assert.That(animator.enabled, Is.True);
                Assert.That(rb.isKinematic, Is.True);
                Assert.That(collider.enabled, Is.True);

                // 2. Re-entrant ResetForPoolReuse inside DeathHandler.OnBeforeDeath must NOT consume next generation's loot.
                int beforeTriggerCount = handler.LootTriggerCount;
                bool resetOnce = true;
                handler.OnBeforeDeath += _ =>
                {
                    if (resetOnce)
                    {
                        resetOnce = false;
                        health.ResetForPoolReuse();
                    }
                };
                health.TakeDamage(DamageData.True(200f));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(beforeTriggerCount));
                Assert.That(health.IsAlive, Is.True);
                Assert.That(health.HasTriggeredLootInActivation, Is.False);

                // Next real death in the new generation still drops loot once.
                health.TakeDamage(DamageData.True(200f));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(beforeTriggerCount + 1));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }

            // 3. Derived HealthComponent overriding HandleDeath without base must not inherit stale ConfirmedDeath IsKill.
            var derivedGo = new GameObject("DerivedHealthUnit");
            try
            {
                var health = derivedGo.AddComponent<InterceptingHealthComponent>();
                health.SetMaxHealth(100f, healToFull: true);

                var first = health.TakeDamage(DamageData.True(200f));
                Assert.That(first.IsKill, Is.True);

                health.Revive(1f);
                health.InterceptWithoutBase = true;
                DamageResult eventResult = default;
                health.OnDamageTaken += args => eventResult = args.Result;

                var second = health.TakeDamage(DamageData.True(200f));
                Assert.That(second.IsKill, Is.False);
                Assert.That(eventResult.IsKill, Is.False);
                Assert.That(health.IsAlive, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(derivedGo);
            }

            // 4. Active ResetForPoolReuse on a never-killed unit must NOT clobber initial disabled Animator/Collider/Rigidbody setup.
            var freshGo = new GameObject("FreshActiveUnit");
            try
            {
                var animator = freshGo.AddComponent<Animator>();
                var collider = freshGo.AddComponent<BoxCollider>();
                var rb = freshGo.AddComponent<Rigidbody>();
                animator.enabled = false;
                collider.enabled = false;
                rb.isKinematic = false;
                var health = freshGo.AddComponent<HealthComponent>();
                var handler = freshGo.AddComponent<CountingDeathHandler>();
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(DeathHandler).GetField("_ragdollRoot", flags).SetValue(handler, rb);

                handler.SimulateAwake();
                handler.SimulateEnable();
                health.SetMaxHealth(100f, healToFull: true);
                health.ResetForPoolReuse();

                Assert.That(animator.enabled, Is.False);
                Assert.That(collider.enabled, Is.False);
                Assert.That(rb.isKinematic, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(freshGo);
            }

            // 5. Re-entrant ResetForPoolReuse inside overridden PlayDeathSound aborts BEFORE PlayDeathAnimation, Ragdoll, or Loot.
            var soundGo = new GameObject("ReentrantSoundUnit");
            try
            {
                var rb = soundGo.AddComponent<Rigidbody>();
                rb.isKinematic = true;
                var health = soundGo.AddComponent<HealthComponent>();
                var handler = soundGo.AddComponent<ReentrantSoundDeathHandler>();
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(DeathHandler).GetField("_enableRagdoll", flags).SetValue(handler, true);
                typeof(DeathHandler).GetField("_ragdollRoot", flags).SetValue(handler, rb);

                handler.SimulateAwake();
                handler.SimulateEnable();
                health.SetMaxHealth(100f, healToFull: true);

                bool resetOnce = true;
                handler.OnPlayDeathSound = () =>
                {
                    if (resetOnce)
                    {
                        resetOnce = false;
                        health.ResetForPoolReuse();
                    }
                };

                health.TakeDamage(DamageData.True(200f));
                Assert.That(health.IsAlive, Is.True);
                Assert.That(handler.AnimationCount, Is.EqualTo(0));
                Assert.That(handler.RagdollCount, Is.EqualTo(0));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(0));
                Assert.That(rb.isKinematic, Is.True);
            }
            finally
            {
                Object.DestroyImmediate(soundGo);
            }
        }

        [Test]
        public void HealthComponent_DisallowRevive_BlocksPreventBeforeDeathAndRevive()
        {
            var go = new GameObject("NonRevivableBoss");
            try
            {
                var health = go.AddComponent<HealthComponent>();
                health.SetMaxHealth(100f, healToFull: true);
                health.AllowRevive = false;

                bool preventInvoked = false;
                DeathRecoveryToken seenToken = null;
                int deathCount = 0;

                health.OnTryPreventDeath += _ => { preventInvoked = true; return true; };
                health.OnBeforeDeath += (_, token) => seenToken = token;
                health.OnDeath += _ => deathCount++;

                health.TakeDamage(DamageData.True(200f));

                Assert.That(preventInvoked, Is.False);
                Assert.That(seenToken, Is.Null);
                Assert.That(deathCount, Is.EqualTo(1));
                Assert.That(health.IsAlive, Is.False);

                // Direct Revive(), SetHealth(), RestoreToFull(), and SetMaxHealth(..., true) are all rejected when AllowRevive is false.
                health.Revive(1f);
                health.SetHealth(50f);
                health.RestoreToFull();
                health.SetMaxHealth(200f, healToFull: true);
                Assert.That(health.IsAlive, Is.False);
                Assert.That(health.CurrentHealth, Is.EqualTo(0f));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void HealthComponent_Revivable_RecoversOnceInBeforeDeathThenConfirmsDeathAndLootOnce()
        {
            var go = new GameObject("RevivableBoss");
            try
            {
                var health = go.AddComponent<HealthComponent>();
                var handler = go.AddComponent<CountingDeathHandler>();
                handler.BindHealth(health);
                health.SetMaxHealth(100f, healToFull: true);
                health.AllowRevive = true;

                int revivesRemaining = 1;
                int deathCount = 0;
                int reviveCount = 0;
                DeathRecoveryToken captured = null;

                health.OnBeforeDeath += (_, token) =>
                {
                    captured = token;
                    if (revivesRemaining > 0 && token != null && token.CanRestore(health))
                    {
                        revivesRemaining--;
                        health.RestoreHealthDuringDeath(50f, token);
                    }
                };
                health.OnDeath += _ => deathCount++;
                health.OnRevived += () => reviveCount++;

                // First lethal hit: revived before confirmed death; IsKill is false and loot must NOT fire.
                var firstResult = health.TakeDamage(DamageData.True(150f));
                Assert.That(firstResult.IsKill, Is.False);
                Assert.That(health.IsAlive, Is.True);
                Assert.That(health.CurrentHealth, Is.EqualTo(50f).Within(1e-4f));
                Assert.That(reviveCount, Is.EqualTo(1));
                Assert.That(deathCount, Is.EqualTo(0));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(0));
                Assert.That(captured.IsValid, Is.False);

                // Second lethal hit: revives exhausted -> confirmed death and loot fire once.
                var secondResult = health.TakeDamage(DamageData.True(150f));
                Assert.That(secondResult.IsKill, Is.True);
                Assert.That(health.IsAlive, Is.False);
                Assert.That(deathCount, Is.EqualTo(1));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(1));

                // Post-death Revive() starts a new life: second confirmed death still fires OnDeath,
                // while DeathHandler suppresses duplicate loot within the same activation generation.
                go.SetActive(true);
                health.Revive(1f);
                var thirdResult = health.TakeDamage(DamageData.True(150f));
                Assert.That(thirdResult.IsKill, Is.True);
                Assert.That(deathCount, Is.EqualTo(2));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(1));

                // Explicit pool reuse advances ActivationGeneration and allows loot on the new spawn.
                go.SetActive(true);
                health.ResetForPoolReuse();
                health.TakeDamage(DamageData.True(150f));
                Assert.That(deathCount, Is.EqualTo(3));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(2));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void HealthComponent_TryPreventDeath_PreservesMinimumHealthAndReportsNonKill()
        {
            var go = new GameObject("PreventedUnit");
            try
            {
                var health = go.AddComponent<HealthComponent>();
                health.SetMaxHealth(100f, healToFull: true);
                health.OnTryPreventDeath += _ => true;
                int deaths = 0;
                health.OnDeath += _ => deaths++;

                var result = health.TakeDamage(DamageData.True(200f));
                Assert.That(result.IsKill, Is.False);
                Assert.That(health.IsAlive, Is.True);
                Assert.That(health.CurrentHealth, Is.GreaterThanOrEqualTo(1f));
                Assert.That(deaths, Is.EqualTo(0));
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void HealthComponent_AndDeathHandler_FrozenDisallowRevive_BindRebindLootDedup_AndSyncReviveReKill()
        {
            var go = new GameObject("EdgeCaseUnit");
            try
            {
                var health = go.AddComponent<HealthComponent>();
                var handler = go.AddComponent<CountingDeathHandler>();
                handler.BindHealth(health);
                health.SetMaxHealth(100f, healToFull: true);

                // 1. DisallowRevive frozen during OnBeforeDeath cannot be bypassed by toggling AllowRevive + calling Revive().
                health.AllowRevive = false;
                health.OnBeforeDeath += (_, _) =>
                {
                    health.AllowRevive = true;
                    health.Revive(1f);
                };
                int deaths = 0;
                health.OnDeath += _ => deaths++;
                health.SetHealth(0f);
                Assert.That(deaths, Is.EqualTo(1));
                Assert.That(health.IsAlive, Is.False);
                Assert.That(handler.LootTriggerCount, Is.EqualTo(1));

                // 2. Rebinding handler(null -> same health) after revive in same activation must NOT double-drop loot.
                go.SetActive(true);
                health.AllowRevive = true;
                health.Revive(1f);
                handler.BindHealth(null);
                handler.BindHealth(health);
                var secondKill = health.TakeDamage(DamageData.True(200f));
                Assert.That(secondKill.IsKill, Is.True);
                Assert.That(deaths, Is.EqualTo(2));
                Assert.That(handler.LootTriggerCount, Is.EqualTo(1));

                // 3. Synchronous Revive + immediate lethal hit inside OnDeath does not leave a 0-HP living zombie.
                go.SetActive(true);
                health.ResetForPoolReuse();
                int syncKills = 0;
                health.OnDeath += _ =>
                {
                    syncKills++;
                    if (syncKills == 1)
                    {
                        health.Revive(1f);
                        health.TakeDamage(DamageData.True(200f));
                    }
                };
                var outerKill = health.TakeDamage(DamageData.True(200f));
                Assert.That(outerKill.IsKill, Is.True);
                Assert.That(syncKills, Is.EqualTo(2));
                Assert.That(health.IsAlive, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
