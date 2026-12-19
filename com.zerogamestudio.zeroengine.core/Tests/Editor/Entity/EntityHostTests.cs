using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.Entity;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.Tests.Core
{
    public sealed class EntityHostTests
    {
        private interface ITestComponent : IEntityTickableComponent
        {
            bool Alive { get; set; }
            int LogicTicks { get; }
            int PhysicTicks { get; }
        }

        private sealed class AlphaComp : ITestComponent
        {
            public bool Alive { get; set; } = true;
            public int LogicTicks { get; private set; }
            public int PhysicTicks { get; private set; }
            public Action OnLogic;
            public Action OnPhysic;
            public void LogicUpdate() { LogicTicks++; OnLogic?.Invoke(); }
            public void PhysicUpdate() { PhysicTicks++; OnPhysic?.Invoke(); }
        }

        private sealed class BetaComp : ITestComponent
        {
            public bool Alive { get; set; } = true;
            public int LogicTicks { get; private set; }
            public int PhysicTicks { get; private set; }
            public Action OnLogic;
            public Action OnPhysic;
            public void LogicUpdate() { LogicTicks++; OnLogic?.Invoke(); }
            public void PhysicUpdate() { PhysicTicks++; OnPhysic?.Invoke(); }
        }

        private sealed class DelegateListener : IEntityLifecycleListener
        {
            public Action<EntityLifecycleIdentity> Activated;
            public Action<EntityLifecycleIdentity, DeathAbortReason> DeathAborted;
            public Action<EntityLifecycleIdentity> LifeReset;
            public Action<EntityLifecycleIdentity> ConfirmedDeath;
            public Action<EntityLifecycleIdentity, DeathLifecycleOutcome> LifeTerminated;
            public Action<EntityLifecycleIdentity> Deactivating;

            public void OnEntityActivated(EntityLifecycleIdentity identity) => Activated?.Invoke(identity);
            public void OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason) => DeathAborted?.Invoke(identity, reason);
            public void OnEntityLifeReset(EntityLifecycleIdentity identity) => LifeReset?.Invoke(identity);
            public void OnEntityConfirmedDeath(EntityLifecycleIdentity identity) => ConfirmedDeath?.Invoke(identity);
            public void OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) => LifeTerminated?.Invoke(identity, outcome);
            public void OnEntityDeactivating(EntityLifecycleIdentity closingIdentity) => Deactivating?.Invoke(closingIdentity);
        }

        private sealed class DelegateDeathCallbacks<TContext> : IEntityDeathCallbacks<TContext>
        {
            public Func<TContext, bool> ValidCheck;
            public Func<TContext, bool> PreventCheck;
            public Func<TContext, bool> OpenRecoveryCheck;
            public Action<TContext, DeathRecoveryToken> BeforeDeath;
            public Action<TContext> Presentation;
            public Func<TContext, bool> AliveAfterCheck;
            public Action<TContext, EntityLifecycleIdentity> ConfirmedLocal;
            public Action<TContext, EntityLifecycleIdentity> ConfirmedGlobal;
            public Action<TContext, EntityLifecycleIdentity, DeathLifecycleOutcome> BeforeTerminated;
            public Action<TContext, EntityLifecycleIdentity, DeathLifecycleOutcome> PostCleanup;

            public bool IsExecutionStillValid(TContext context) => ValidCheck == null || ValidCheck(context);
            public bool TryPreventDeath(TContext context) => PreventCheck != null && PreventCheck(context);
            public bool CanOpenRecoveryWindow(TContext context) => OpenRecoveryCheck == null || OpenRecoveryCheck(context);
            public void InvokeBeforeDeath(TContext context, DeathRecoveryToken recoveryToken) => BeforeDeath?.Invoke(context, recoveryToken);
            public void OnPresentationBeforeConfirmation(TContext context) => Presentation?.Invoke(context);
            public bool IsAliveAfterBeforeDeath(TContext context) => AliveAfterCheck != null && AliveAfterCheck(context);
            public void OnConfirmedDeathLocal(TContext context, EntityLifecycleIdentity identity) => ConfirmedLocal?.Invoke(context, identity);
            public void OnConfirmedDeathGlobal(TContext context, EntityLifecycleIdentity identity) => ConfirmedGlobal?.Invoke(context, identity);
            public void OnBeforeLifeTerminated(TContext context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) => BeforeTerminated?.Invoke(context, identity, outcome);
            public void OnPostDeathCleanup(TContext context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) => PostCleanup?.Invoke(context, identity, outcome);
        }

        private sealed class DisposableTracker : IDisposable
        {
            public int DisposeCount;
            public Action OnDispose;
            public void Dispose() { DisposeCount++; OnDispose?.Invoke(); }
        }

        [Test]
        public void EntityLifecycleIdentity_IsExactly8Bytes_AndHostInstanceIdsAreGloballyUniqueNonZero()
        {
            Assert.That(Marshal.SizeOf<EntityLifecycleIdentity>(), Is.EqualTo(8));
            Assert.That(default(EntityLifecycleIdentity).IsValid, Is.False);
            Assert.That(new EntityLifecycleIdentity(1u, 0u).IsValid, Is.False);
            Assert.That(new EntityLifecycleIdentity(0u, 1u).IsValid, Is.False);
            Assert.That(new EntityLifecycleIdentity(1u, 1u).IsValid, Is.True);

            var hostA = new EntityHost<object, object>();
            var hostB = new EntityHost<ITestComponent, string>();
            Assert.That(hostA.HostInstanceId, Is.GreaterThan(0u));
            Assert.That(hostB.HostInstanceId, Is.GreaterThan(0u));
            Assert.That(hostA.HostInstanceId, Is.Not.EqualTo(hostB.HostInstanceId));
        }

        [Test]
        public void FullStateTransitionTable_Guards_DeactivatingRejection_AndPreReturnVerification()
        {
            var host = new EntityHost<object, object>();
            var callbacks = new DelegateDeathCallbacks<object>();

            // Inactive guards
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Inactive));
            Assert.That(host.ExecuteDeath(host, host, true, true, callbacks), Is.EqualTo(DeathLifecycleOutcome.SupersededByReactivation));
            Assert.That(host.Deactivate(), Is.False);
            Assert.That(host.Deactivate(1u), Is.False);

            // Activate & idempotency
            Assert.That(host.TryActivate(out var id1), Is.True);
            Assert.That(id1.IsValid, Is.True);
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(host.TryActivate(out var id1Again), Is.True);
            Assert.That(id1Again, Is.EqualTo(id1));
            Assert.That(host.TryEnsureActivated(out var ensured), Is.True);
            Assert.That(ensured, Is.EqualTo(id1));

            // Stale Deactivate(wrongGen) is a zero-side-effect no-op.
            Assert.That(host.Deactivate(id1.ActivationGeneration + 99u), Is.False);
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(host.IsCurrentLife(id1), Is.True);

            // During Deactivating (even with 0 teardowns): OnEntityDeactivating runs, TryActivate/TryEnsureActivated/ExecuteDeath rejected.
            bool deactivatingSawPhase = false;
            bool reactivateDuringDeactivating = true;
            bool ensureDuringDeactivating = true;
            DeathLifecycleOutcome deathDuringDeactivating = DeathLifecycleOutcome.ConfirmedDeath;
            EntityLifecycleIdentity closingSeen = default;
            var listener = new DelegateListener
            {
                Deactivating = closingId =>
                {
                    closingSeen = closingId;
                    deactivatingSawPhase = host.Phase == EntityLifecyclePhase.Deactivating && !host.IsActive;
                    reactivateDuringDeactivating = host.TryActivate(out _);
                    ensureDuringDeactivating = host.TryEnsureActivated(out _);
                    deathDuringDeactivating = host.ExecuteDeath(host, host, true, true, callbacks);
                }
            };
            host.AddLifecycleListener(listener);
            Assert.That(host.RegisteredTeardownCount, Is.EqualTo(0));
            Assert.That(host.Deactivate(id1.ActivationGeneration), Is.True);
            Assert.That(closingSeen, Is.EqualTo(id1));
            Assert.That(deactivatingSawPhase, Is.True);
            Assert.That(reactivateDuringDeactivating, Is.False);
            Assert.That(ensureDuringDeactivating, Is.False);
            Assert.That(deathDuringDeactivating, Is.EqualTo(DeathLifecycleOutcome.SupersededByReactivation));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Inactive));
            host.RemoveLifecycleListener(listener);

            // TryActivate returns false if a listener deactivates during OnEntityActivated broadcast.
            var killerOnActivate = new DelegateListener
            {
                Activated = id => host.Deactivate(id.ActivationGeneration)
            };
            host.AddLifecycleListener(killerOnActivate);
            Assert.That(host.TryActivate(out var deadOnArrival), Is.False);
            Assert.That(deadOnArrival, Is.EqualTo(default(EntityLifecycleIdentity)));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Inactive));
            host.RemoveLifecycleListener(killerOnActivate);
        }

        [Test]
        public void ExecuteDeath_AllAbortReasons_ConfirmedOrder_SilentDeath_AndUncommittedCancellation()
        {
            var host = new EntityHost<object, object>();
            Assert.That(host.TryActivate(out var id1), Is.True);

            var log = new List<string>();
            var listenerA = new DelegateListener
            {
                DeathAborted = (id, reason) => log.Add($"abort:{id}:{reason}"),
                ConfirmedDeath = id => log.Add($"confirmed-listener-A:{id}"),
                LifeTerminated = (id, outcome) => log.Add($"terminated-listener-A:{id}:{outcome}")
            };
            host.AddLifecycleListener(listenerA);

            // 1. Prevented
            var preventCb = new DelegateDeathCallbacks<object> { PreventCheck = _ => true };
            Assert.That(host.ExecuteDeath(host, host, true, true, preventCb), Is.EqualTo(DeathLifecycleOutcome.Prevented));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(log, Is.EqualTo(new[] { $"abort:{id1}:Prevented" }));
            log.Clear();

            // 2. RecoveredBeforeDeath
            var recoverCb = new DelegateDeathCallbacks<object> { AliveAfterCheck = _ => true };
            Assert.That(host.ExecuteDeath(host, host, true, true, recoverCb), Is.EqualTo(DeathLifecycleOutcome.RecoveredBeforeDeath));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(log, Is.EqualTo(new[] { $"abort:{id1}:RecoveredBeforeDeath" }));
            log.Clear();

            // 3. Cancelled (ownership lost before commit -> does NOT commit death, closes window, restores Active)
            bool stillValid = true;
            DeathRecoveryToken leakedToken = null;
            int confirmedCount = 0;
            var cancelCb = new DelegateDeathCallbacks<object>
            {
                ValidCheck = _ => stillValid,
                BeforeDeath = (_, token) => { leakedToken = token; stillValid = false; },
                ConfirmedLocal = (_, _) => confirmedCount++
            };
            Assert.That(host.ExecuteDeath(host, host, true, true, cancelCb), Is.EqualTo(DeathLifecycleOutcome.Cancelled));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(host.HasTerminatedCurrentLife, Is.False);
            Assert.That(host.ConfirmedDeathCountInActivation, Is.EqualTo(0));
            Assert.That(confirmedCount, Is.EqualTo(0));
            Assert.That(leakedToken.IsValid, Is.False);
            Assert.That(log, Is.EqualTo(new[] { $"abort:{id1}:Cancelled" }));
            log.Clear();

            // 4. ExceptionRollback
            var throwCb = new DelegateDeathCallbacks<object>
            {
                BeforeDeath = (_, _) => throw new InvalidOperationException("boom")
            };
            Assert.Throws<InvalidOperationException>(() => host.ExecuteDeath(host, host, true, true, throwCb));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(host.IsDying, Is.False);
            Assert.That(log, Is.EqualTo(new[] { $"abort:{id1}:ExceptionRollback" }));
            log.Clear();

            // 5. ConfirmedDeath exact 6-step ordering + frozen confirmedUpperBound + TryActivate/TryEnsureActivated semantics
            var lateListener = new DelegateListener { ConfirmedDeath = id => log.Add($"late:{id}") };
            var confirmedCb = new DelegateDeathCallbacks<object>
            {
                ConfirmedLocal = (_, id) =>
                {
                    log.Add($"1-local:{id}:{host.Phase}");
                    host.AddLifecycleListener(lateListener); // Must NOT receive current confirmed wave
                },
                ConfirmedGlobal = (_, id) => log.Add($"3-global:{id}"),
                BeforeTerminated = (_, id, outcome) => log.Add($"4-before-term:{id}:{outcome}"),
                PostCleanup = (_, id, outcome) => log.Add($"6-cleanup:{id}:{outcome}")
            };
            Assert.That(host.ExecuteDeath(host, host, true, false, confirmedCb), Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.ConfirmedDead));
            Assert.That(host.CaptureSnapshot().LastTerminationOutcome, Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(log, Is.EqualTo(new[]
            {
                $"1-local:{id1}:ConfirmedDead",
                $"confirmed-listener-A:{id1}",
                $"3-global:{id1}",
                $"4-before-term:{id1}:ConfirmedDeath",
                $"terminated-listener-A:{id1}:ConfirmedDeath",
                $"6-cleanup:{id1}:ConfirmedDeath"
            }));
            // Already ConfirmedDead: TryActivate returns false, TryEnsureActivated preserves ConfirmedDead, ExecuteDeath returns AlreadyDying.
            Assert.That(host.TryActivate(out _), Is.False);
            Assert.That(host.TryEnsureActivated(out var stillDeadId), Is.True);
            Assert.That(stillDeadId, Is.EqualTo(id1));
            Assert.That(host.ExecuteDeath(host, host, false, false, confirmedCb), Is.EqualTo(DeathLifecycleOutcome.AlreadyDying));

            // 6. ForcedSilentDeath skips prevent/token, sets SilentTerminated, runs cleanup once
            host.RemoveLifecycleListener(lateListener);
            Assert.That(host.TryForceResetLife(id1, out var id2), Is.True);
            log.Clear();
            bool preventCalled = false;
            DeathRecoveryToken silentToken = null;
            var silentCb = new DelegateDeathCallbacks<object>
            {
                PreventCheck = _ => { preventCalled = true; return true; },
                BeforeDeath = (_, token) => silentToken = token,
                BeforeTerminated = (_, id, outcome) => log.Add($"4-before-term:{id}:{outcome}:{host.Phase}"),
                PostCleanup = (_, id, outcome) => log.Add($"6-cleanup:{id}:{outcome}")
            };
            Assert.That(host.ExecuteDeath(host, host, false, true, silentCb), Is.EqualTo(DeathLifecycleOutcome.ForcedSilentDeath));
            Assert.That(preventCalled, Is.False);
            Assert.That(silentToken, Is.Null);
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.SilentTerminated));
            Assert.That(log, Is.EqualTo(new[]
            {
                $"4-before-term:{id2}:ForcedSilentDeath:SilentTerminated",
                $"terminated-listener-A:{id2}:ForcedSilentDeath",
                $"6-cleanup:{id2}:ForcedSilentDeath"
            }));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ExecuteDeath_PredicateReactivatesBeforeCommit_SupersedesWithoutCorruptingNewGeneration(bool triggerDeathEvents)
        {
            var host = new EntityHost<object, object>();
            Assert.That(host.TryActivate(out var g1), Is.True);

            int validCalls = 0;
            bool reactivated = false;
            int confirmedCalls = 0;
            int cleanupCalls = 0;

            var cb = new DelegateDeathCallbacks<object>
            {
                ValidCheck = ctx =>
                {
                    validCalls++;
                    // Trigger deactivation + reactivation on the final pre-commit validity check (after OnPresentationBeforeConfirmation).
                    if (!reactivated && validCalls >= 3)
                    {
                        reactivated = true;
                        Assert.That(host.Deactivate(g1.ActivationGeneration), Is.True);
                        Assert.That(host.TryActivate(out _), Is.True);
                        return true; // Even returning true after reactivation must NOT write terminal state to new gen!
                    }
                    return true;
                },
                ConfirmedLocal = (_, _) => confirmedCalls++,
                PostCleanup = (_, _, _) => cleanupCalls++
            };

            var outcome = host.ExecuteDeath(host, host, triggerDeathEvents, allowRevive: false, cb);

            Assert.That(reactivated, Is.True);
            Assert.That(outcome, Is.EqualTo(DeathLifecycleOutcome.SupersededByReactivation));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.Active));
            Assert.That(host.IsDying, Is.False);
            Assert.That(host.HasTerminatedCurrentLife, Is.False);
            Assert.That(host.HasConfirmedDeathInCurrentLife, Is.False);
            Assert.That(host.ConfirmedDeathCountInActivation, Is.EqualTo(0));
            Assert.That(confirmedCalls, Is.EqualTo(0));
            Assert.That(cleanupCalls, Is.EqualTo(0));
        }

        [Test]
        public void ListenerRemoval_ExceptionIsolation_AndErrorSinkProtection()
        {
            var errors = new List<string>();
            var host = new EntityHost<object, object>(ex =>
            {
                errors.Add(ex.Message);
                throw new Exception("sink-failure-must-be-isolated");
            });

            var events = new List<string>();
            DelegateListener second = null;
            var first = new DelegateListener
            {
                ConfirmedDeath = _ =>
                {
                    events.Add("first-confirmed");
                    host.RemoveLifecycleListener(second); // Immediate cancellation in same wave!
                    throw new InvalidOperationException("first-confirmed-boom");
                },
                LifeTerminated = (_, _) =>
                {
                    events.Add("first-terminated");
                    throw new InvalidOperationException("first-term-boom");
                }
            };
            second = new DelegateListener
            {
                ConfirmedDeath = _ => events.Add("second-confirmed-MUST-NOT-RUN"),
                LifeTerminated = (_, _) => events.Add("second-term-MUST-NOT-RUN")
            };
            var third = new DelegateListener
            {
                ConfirmedDeath = _ => events.Add("third-confirmed"),
                LifeTerminated = (_, _) => events.Add("third-terminated")
            };

            host.AddLifecycleListener(first);
            host.AddLifecycleListener(second);
            host.AddLifecycleListener(third);
            Assert.That(host.TryActivate(out _), Is.True);

            int postCleanupCalls = 0;
            var cb = new DelegateDeathCallbacks<object>
            {
                PostCleanup = (_, _, _) => postCleanupCalls++
            };

            Assert.That(host.ExecuteDeath(host, host, true, false, cb), Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(events, Is.EqualTo(new[] { "first-confirmed", "third-confirmed", "first-terminated", "third-terminated" }));
            Assert.That(postCleanupCalls, Is.EqualTo(1));
            Assert.That(errors, Is.EqualTo(new[] { "first-confirmed-boom", "first-term-boom" }));
        }

        [Test]
        public void RegistryHardening_ReadOnlyByType_SameTypeReplaceDuringTick_AliveFilterDualRemoval_AndTickGuards()
        {
            var host = new EntityHost<ITestComponent, object>();
            Assert.That(host.ReadOnlyComponents, Is.Not.InstanceOf<Dictionary<Type, ITestComponent>>());
            Assert.That(host.TryActivate(out var id1), Is.True);

            var alpha1 = new AlphaComp();
            var alpha2 = new AlphaComp();
            var beta = new BetaComp();
            int nestedLogicAttempt = 0;
            int crossPhysicsTicks = 0;
            alpha1.OnLogic = () =>
            {
                // Same-channel nested TickLogic is ignored; cross-channel TickPhysics succeeds.
                nestedLogicAttempt++;
                host.TickLogic();
                host.TickPhysics();
                crossPhysicsTicks = beta.PhysicTicks;
                // Same-type replacement during iteration: old slot tombstoned, new alpha2 takes effect next tick.
                host.AddComponent(alpha2);
            };

            host.AddComponent(alpha1);
            host.AddComponent(beta);
            host.TickLogic();

            Assert.That(nestedLogicAttempt, Is.EqualTo(1));
            Assert.That(crossPhysicsTicks, Is.EqualTo(1));
            Assert.That(alpha1.LogicTicks, Is.EqualTo(1));
            Assert.That(alpha2.LogicTicks, Is.EqualTo(0));
            Assert.That(beta.LogicTicks, Is.EqualTo(1));
            Assert.That(host.GetComponent<AlphaComp>(), Is.SameAs(alpha2));

            // Next tick runs alpha2, not alpha1.
            host.TickLogic();
            Assert.That(alpha1.LogicTicks, Is.EqualTo(1));
            Assert.That(alpha2.LogicTicks, Is.EqualTo(1));

            // isAliveFilter removes dead component from BOTH _byType and _ordered cleanly.
            alpha2.Alive = false;
            host.TickLogic(isAliveFilter: c => c.Alive);
            Assert.That(host.ContainsComponent<AlphaComp>(), Is.False);
            Assert.That(host.ComponentCount, Is.EqualTo(1));
            Assert.That(host.Components.Count, Is.EqualTo(1));
            Assert.That(host.Components[0], Is.SameAs(beta));

            // stopOnLifeTerminated truncates remaining components once life terminates.
            var freshAlpha = new AlphaComp();
            int betaTicksBefore = beta.LogicTicks;
            freshAlpha.OnLogic = () =>
            {
                host.ExecuteDeath(host, host, false, false, new DelegateDeathCallbacks<object>());
            };
            host.ClearComponents();
            host.AddComponent(freshAlpha);
            host.AddComponent(beta);
            host.TickLogic(stopOnLifeTerminated: true);
            Assert.That(freshAlpha.LogicTicks, Is.EqualTo(1));
            Assert.That(beta.LogicTicks, Is.EqualTo(betaTicksBefore));
        }

        [Test]
        public void TryResetForNextLife_Guards_AndReverifyOnDeactivateInsideBroadcast()
        {
            var host = new EntityHost<object, object> { AllowRevive = true };
            bool resetInsideActivate = true;
            var activateGuard = new DelegateListener
            {
                Activated = id => resetInsideActivate = host.TryForceResetLife(id, out _)
            };
            host.AddLifecycleListener(activateGuard);
            Assert.That(host.TryActivate(out var id1), Is.True);
            Assert.That(resetInsideActivate, Is.False);
            host.RemoveLifecycleListener(activateGuard);

            // DisallowRevive blocks TryResetForNextLife, but TryForceResetLife still works.
            host.AllowRevive = false;
            Assert.That(host.TryResetForNextLife(id1, out _), Is.False);
            Assert.That(host.TryForceResetLife(id1, out var id2), Is.True);
            Assert.That(id2.ActivationGeneration, Is.EqualTo(id1.ActivationGeneration));
            Assert.That(id2.LifeEpoch, Is.EqualTo(2u));

            // Nested TryForceResetLife inside OnEntityLifeReset is rejected, and deactivation causes false return.
            host.AllowRevive = true;
            bool nestedReset = true;
            var resetDeactivator = new DelegateListener
            {
                LifeReset = id =>
                {
                    nestedReset = host.TryResetForNextLife(id, out _);
                    host.Deactivate(id.ActivationGeneration);
                }
            };
            host.AddLifecycleListener(resetDeactivator);
            Assert.That(host.TryResetForNextLife(id2, out var failedId), Is.False);
            Assert.That(nestedReset, Is.False);
            Assert.That(failedId, Is.EqualTo(default(EntityLifecycleIdentity)));
        }

        [Test]
        public void AllocationBudget_ZeroGcHotPaths_AndBoundedRevivableWindow()
        {
            var host = new EntityHost<ITestComponent, object>();
            var alpha = new AlphaComp();
            host.AddComponent(alpha);
            Func<ITestComponent, bool> aliveFilter = c => c.Alive;
            var silentCallbacks = new DelegateDeathCallbacks<object>();
            var disposable = new DisposableTracker();

            // Warm up all internal lists/delegates.
            for (int i = 0; i < 3; i++)
            {
                host.TryActivate(out _);
                host.RegisterTeardown(disposable);
                host.TickLogic(false, aliveFilter);
                host.TickPhysics(false, aliveFilter);
                host.ExecuteDeath(host, host, false, false, silentCallbacks);
                host.Deactivate();
            }

            // 1. TickLogic / TickPhysics -> 0 B
            host.TryActivate(out _);
            Assert.That(() =>
            {
                host.TickLogic(false, aliveFilter);
                host.TickPhysics(false, aliveFilter);
            }, AllocIs.Not.AllocatingGCMemory());

            // 2. Pool cycle + ForcedSilentDeath -> 0 B
            host.Deactivate();
            Assert.That(() =>
            {
                host.TryActivate(out _);
                host.RegisterTeardown(disposable);
                host.ExecuteDeath(host, host, false, false, silentCallbacks);
                host.Deactivate();
            }, AllocIs.Not.AllocatingGCMemory());

            // 3. DisallowRevive ConfirmedDeath -> 0 B
            Assert.That(() =>
            {
                host.TryActivate(out _);
                host.ExecuteDeath(host, host, true, false, silentCallbacks);
                host.Deactivate();
            }, AllocIs.Not.AllocatingGCMemory());

            // 4. Revivable recovery window -> bounded single DeathRecoveryToken allocation (no extra delegate closure)
            var recoverCallbacks = new DelegateDeathCallbacks<object>
            {
                AliveAfterCheck = _ => true
            };
            host.TryActivate(out _);
            host.ExecuteDeath(host, host, true, true, recoverCallbacks); // Warm JIT
            long beforeThread = GC.GetAllocatedBytesForCurrentThread();
            long beforeMono = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong();
            var outcome = host.ExecuteDeath(host, host, true, true, recoverCallbacks);
            long allocatedThread = GC.GetAllocatedBytesForCurrentThread() - beforeThread;
            long allocatedMono = UnityEngine.Profiling.Profiler.GetMonoUsedSizeLong() - beforeMono;
            Assert.That(outcome, Is.EqualTo(DeathLifecycleOutcome.RecoveredBeforeDeath));
            Assert.That(allocatedThread, Is.LessThanOrEqualTo(64L), "Must allocate at most one DeathRecoveryToken (no extra delegate/closure).");
            Assert.That(allocatedMono, Is.LessThanOrEqualTo(64L), "Must allocate at most one DeathRecoveryToken on Mono heap.");
        }

        [Test]
        public void CrossGamePrototype_PooledRogueliteMob_AndMultiPhaseRevivableBoss_ZeroPobDependency()
        {
            // Prototype A: Pooled Roguelite Mob across 5 pool cycles
            var mobHost = new EntityHost<ITestComponent, string>();
            var mobBrain = new AlphaComp();
            mobHost.AddComponent(mobBrain);
            int mobDeaths = 0;
            int mobRecycles = 0;
            var mobCallbacks = new DelegateDeathCallbacks<string>
            {
                ConfirmedLocal = (_, _) => mobDeaths++,
                PostCleanup = (_, id, _) =>
                {
                    mobRecycles++;
                    mobHost.Deactivate(id.ActivationGeneration);
                }
            };
            EntityLifecycleIdentity firstSpawnId = default;
            for (int cycle = 0; cycle < 5; cycle++)
            {
                Assert.That(mobHost.TryActivate(out var id), Is.True);
                if (cycle == 0) firstSpawnId = id;
                mobHost.TickLogic(true);
                Assert.That(mobHost.ExecuteDeath("mob", null, true, false, mobCallbacks), Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
                Assert.That(mobHost.Phase, Is.EqualTo(EntityLifecyclePhase.Inactive));
                // Stale generation from cycle 0 can never deactivate later cycles.
                Assert.That(mobHost.Deactivate(firstSpawnId.ActivationGeneration), Is.False);
            }
            Assert.That(mobDeaths, Is.EqualTo(5));
            Assert.That(mobRecycles, Is.EqualTo(5));
            Assert.That(mobBrain.LogicTicks, Is.EqualTo(5));

            // Prototype B: Multi-phase revivable RPG Boss (Prevent -> Pre-death Token Revive -> Phase2 Confirmed + NextLife -> Phase3 Final Death)
            var bossHost = new EntityHost<ITestComponent, string> { AllowRevive = true };
            Assert.That(bossHost.TryActivate(out var phase1Id), Is.True);
            int bossHp = 0;
            int phase = 1;
            int invulnCharges = 1;
            int reviveCharges = 1;
            int confirmedDeaths = 0;
            var bossCallbacks = new DelegateDeathCallbacks<string>
            {
                PreventCheck = _ =>
                {
                    if (invulnCharges <= 0) return false;
                    invulnCharges--;
                    bossHp = 10;
                    return true;
                },
                BeforeDeath = (ctx, token) =>
                {
                    if (reviveCharges > 0 && token != null && token.CanRestore(ctx))
                    {
                        reviveCharges--;
                        bossHp = 100;
                        phase = 2;
                    }
                },
                AliveAfterCheck = _ => bossHp > 0,
                ConfirmedLocal = (_, _) => confirmedDeaths++
            };

            // Lethal hit 1 -> prevented by invuln charge
            Assert.That(bossHost.ExecuteDeath("boss", "boss", true, true, bossCallbacks), Is.EqualTo(DeathLifecycleOutcome.Prevented));
            Assert.That(phase, Is.EqualTo(1));

            // Lethal hit 2 -> recovered before death via scoped token into Phase 2
            bossHp = 0;
            Assert.That(bossHost.ExecuteDeath("boss", "boss", true, true, bossCallbacks), Is.EqualTo(DeathLifecycleOutcome.RecoveredBeforeDeath));
            Assert.That(phase, Is.EqualTo(2));
            Assert.That(confirmedDeaths, Is.EqualTo(0));

            // Lethal hit 3 -> confirmed death of Phase 2, then explicit NextLife into Phase 3 (allowRevive = false)
            bossHp = 0;
            Assert.That(bossHost.ExecuteDeath("boss", "boss", true, true, bossCallbacks), Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(bossHost.ConfirmedDeathCountInActivation, Is.EqualTo(1));
            Assert.That(bossHost.TryResetForNextLife(phase1Id, out var phase3Id), Is.True);
            Assert.That(phase3Id.LifeEpoch, Is.EqualTo(2u));

            // Lethal hit 4 -> final confirmed death in Phase 3
            bossHp = 0;
            Assert.That(bossHost.ExecuteDeath("boss", "boss", true, false, bossCallbacks), Is.EqualTo(DeathLifecycleOutcome.ConfirmedDeath));
            Assert.That(bossHost.ConfirmedDeathCountInActivation, Is.EqualTo(2));
            Assert.That(confirmedDeaths, Is.EqualTo(2));
            Assert.That(bossHost.TryResetForNextLife(phase3Id, out _), Is.False);
        }

        private class PlainComponent
        {
            public bool Alive = true;
            public int LogicCount;
            public int PhysicsCount;
            public Action OnLogic;
            public Action OnPhysics;
        }

        private sealed class PlainComponentB : PlainComponent { }

        [Test]
        public void TickLogicAndPhysics_DelegateOverload_FiltersDeadTruncatesOnLifeChangeAndAllocatesZeroBytes()
        {
            var host = new EntityHost<PlainComponent, object>();
            host.TryActivate(out _);

            var dead = new PlainComponent { Alive = false };
            var live = new PlainComponentB();
            host.AddComponent(dead);
            host.AddComponent(live);

            Action<PlainComponent> logicAction = static c => { c.LogicCount++; c.OnLogic?.Invoke(); };
            Action<PlainComponent> physicsAction = static c => { c.PhysicsCount++; c.OnPhysics?.Invoke(); };
            Func<PlainComponent, bool> aliveFilter = static c => c.Alive;

            host.TickLogic(logicAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
            Assert.That(dead.LogicCount, Is.EqualTo(0));
            Assert.That(host.ContainsComponent<PlainComponent>(), Is.False);
            Assert.That(live.LogicCount, Is.EqualTo(1));

            host.TickPhysics(physicsAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
            Assert.That(live.PhysicsCount, Is.EqualTo(1));

            // Warmup & 0B GC budget
            for (int i = 0; i < 4; i++)
            {
                host.TickLogic(logicAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
                host.TickPhysics(physicsAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
            }
            Assert.That(() =>
            {
                host.TickLogic(logicAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
                host.TickPhysics(physicsAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
            }, UnityEngine.TestTools.Constraints.Is.Not.AllocatingGCMemory());

            // Mid-tick life reset truncates subsequent components
            var first = new PlainComponent { OnLogic = () => host.TryForceResetLife(host.CurrentIdentity, out _) };
            host.ClearComponents();
            host.AddComponent(first);
            host.AddComponent(live);
            int beforeLive = live.LogicCount;
            host.TickLogic(logicAction, stopOnLifeTerminated: false, isAliveFilter: aliveFilter);
            Assert.That(first.LogicCount, Is.EqualTo(1));
            Assert.That(live.LogicCount, Is.EqualTo(beforeLive));
        }

        [Test]
        public void IsAliveFilter_ReenteringLifecycleOrReactivation_AbortsStaleTickAndNeverRemovesNewGenComponent()
        {
            // Case 1: isAliveFilter resets life and returns true -> stale tick must NOT invoke component across all 4 overloads!
            for (int mode = 0; mode < 4; mode++)
            {
                var host = new EntityHost<ITestComponent, object>();
                host.TryActivate(out _);
                var comp = new AlphaComp();
                host.AddComponent(comp);
                int invoked = 0;

                Func<ITestComponent, bool> resetAndReturnTrue = item =>
                {
                    host.TryForceResetLife(host.CurrentIdentity, out _);
                    return true;
                };

                switch (mode)
                {
                    case 0: host.TickLogic(isAliveFilter: resetAndReturnTrue); break;
                    case 1: host.TickPhysics(isAliveFilter: resetAndReturnTrue); break;
                    case 2: host.TickLogic(_ => invoked++, isAliveFilter: resetAndReturnTrue); break;
                    case 3: host.TickPhysics(_ => invoked++, isAliveFilter: resetAndReturnTrue); break;
                }

                Assert.That(comp.LogicTicks, Is.Zero, $"Mode {mode}: stale LogicUpdate must not run after filter reset life.");
                Assert.That(comp.PhysicTicks, Is.Zero, $"Mode {mode}: stale PhysicUpdate must not run after filter reset life.");
                Assert.That(invoked, Is.Zero, $"Mode {mode}: stale delegate must not run after filter reset life.");
                Assert.That(host.ComponentCount, Is.EqualTo(1));
            }

            // Case 2: isAliveFilter deactivates, reactivates, and re-registers the SAME component instance, then returns false ->
            // stale tick MUST NOT remove the newly activated generation's component!
            for (int mode = 0; mode < 4; mode++)
            {
                var host = new EntityHost<ITestComponent, object>();
                host.TryActivate(out _);
                var comp = new AlphaComp();
                host.AddComponent(comp);

                Func<ITestComponent, bool> reactivateAndReturnFalse = c =>
                {
                    host.Deactivate();
                    host.TryActivate(out _);
                    host.ClearComponents();
                    host.AddComponent(c);
                    return false;
                };

                switch (mode)
                {
                    case 0: host.TickLogic(isAliveFilter: reactivateAndReturnFalse); break;
                    case 1: host.TickPhysics(isAliveFilter: reactivateAndReturnFalse); break;
                    case 2: host.TickLogic(_ => { }, isAliveFilter: reactivateAndReturnFalse); break;
                    case 3: host.TickPhysics(_ => { }, isAliveFilter: reactivateAndReturnFalse); break;
                }

                Assert.That(host.ComponentCount, Is.EqualTo(1), $"Mode {mode}: stale filter returning false must not remove new generation component.");
                Assert.That(host.ContainsComponent<AlphaComp>(), Is.True);
            }
        }
    }
}
