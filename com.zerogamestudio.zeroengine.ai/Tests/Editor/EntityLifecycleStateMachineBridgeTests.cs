using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.Entity;
using ZeroEngine.FSM;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.AI.Tests
{
    public sealed class EntityLifecycleStateMachineBridgeTests
    {
        private sealed class DummyCallbacks : IEntityDeathCallbacks<object>
        {
            public Func<object, bool> ValidCheck;
            public Func<object, bool> PreventCheck;
            public Action<object, DeathRecoveryToken> BeforeDeath;
            public Func<object, bool> AliveAfterCheck;

            public bool IsExecutionStillValid(object context) => ValidCheck == null || ValidCheck(context);
            public bool TryPreventDeath(object context) => PreventCheck != null && PreventCheck(context);
            public bool CanOpenRecoveryWindow(object context) => true;
            public void InvokeBeforeDeath(object context, DeathRecoveryToken recoveryToken) => BeforeDeath?.Invoke(context, recoveryToken);
            public void OnPresentationBeforeConfirmation(object context) { }
            public bool IsAliveAfterBeforeDeath(object context) => AliveAfterCheck != null && AliveAfterCheck(context);
            public void OnConfirmedDeathLocal(object context, EntityLifecycleIdentity identity) { }
            public void OnConfirmedDeathGlobal(object context, EntityLifecycleIdentity identity) { }
            public void OnBeforeLifeTerminated(object context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
            public void OnPostDeathCleanup(object context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
        }

        [Test]
        public void DualModes_ThreeLayerEnableDisablePermutations_AndLateBindDeathAbortedRecovery()
        {
            // 1. componentGated=true requires BOTH Host Active AND component enabled
            var host = new EntityHost<object, object>();
            var gated = new EntityLifecycleStateMachineBridge(componentGated: true);
            var events = new List<string>();
            gated.OnExecutionActivated += id => events.Add($"act:{id}");
            gated.OnExecutionDeactivated += id => events.Add($"deact:{id}");

            gated.Bind(host);
            Assert.That(gated.IsExecutionActive, Is.False);

            Assert.That(host.TryActivate(out var g1), Is.True);
            Assert.That(gated.IsExecutionActive, Is.False); // Component still disabled

            gated.NotifyComponentEnabled();
            Assert.That(gated.IsExecutionActive, Is.True);
            Assert.That(gated.ActiveIdentity, Is.EqualTo(g1));
            uint epoch1 = gated.ExecutionEpoch;

            // Independent component disable + re-enable must bump ExecutionEpoch!
            gated.NotifyComponentDisabled();
            Assert.That(gated.IsExecutionActive, Is.False);
            Assert.That(gated.ExecutionEpoch, Is.Not.EqualTo(epoch1));
            uint epochDisabled = gated.ExecutionEpoch;

            gated.NotifyComponentEnabled();
            Assert.That(gated.IsExecutionActive, Is.True);
            Assert.That(gated.ExecutionEpoch, Is.Not.EqualTo(epochDisabled));
            gated.Dispose();

            // 2. Late bind during Dying recovers across ALL 4 DeathAbortReason paths (Prevented, Recovered, Cancelled, ExceptionRollback)
            foreach (var reason in new[] { DeathAbortReason.Prevented, DeathAbortReason.RecoveredBeforeDeath, DeathAbortReason.Cancelled, DeathAbortReason.ExceptionRollback })
            {
                var h = new EntityHost<object, object>();
                Assert.That(h.TryActivate(out var id), Is.True);
                var lateBridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bool boundDuringDying = false;

                var cb = new DummyCallbacks
                {
                    PreventCheck = _ =>
                    {
                        if (reason == DeathAbortReason.Prevented)
                        {
                            lateBridge.Bind(h);
                            boundDuringDying = !lateBridge.IsExecutionActive;
                            return true;
                        }
                        return false;
                    },
                    ValidCheck = _ =>
                    {
                        if (reason == DeathAbortReason.Cancelled && boundDuringDying)
                            return false;
                        return true;
                    },
                    BeforeDeath = (_, _) =>
                    {
                        if (reason != DeathAbortReason.Prevented)
                        {
                            lateBridge.Bind(h);
                            boundDuringDying = !lateBridge.IsExecutionActive;
                        }
                        if (reason == DeathAbortReason.ExceptionRollback)
                            throw new InvalidOperationException("rollback");
                    },
                    AliveAfterCheck = _ => reason == DeathAbortReason.RecoveredBeforeDeath
                };

                if (reason == DeathAbortReason.ExceptionRollback)
                    Assert.Throws<InvalidOperationException>(() => h.ExecuteDeath(h, h, true, true, cb));
                else
                    h.ExecuteDeath(h, h, true, true, cb);

                Assert.That(boundDuringDying, Is.True, $"Expected inactive while Dying for {reason}");
                Assert.That(lateBridge.IsExecutionActive, Is.True, $"Expected recovered active after {reason}");
                Assert.That(lateBridge.ActiveIdentity, Is.EqualTo(id));
                lateBridge.Dispose();
            }
        }

        [Test]
        public void LifeReset_TwoPhaseHandoff_ExitThrowRecovery_G3NoClobber_AndComponentToggleDuringExit()
        {
            // 1. Exit throws -> finally STILL restores new life and invokes OnExecutionLifeResetEntered!
            {
                var errors = new List<Exception>();
                var host = new EntityHost<object, object>(ex => errors.Add(ex)) { AllowRevive = true };
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(host);
                Assert.That(host.TryActivate(out var id1), Is.True);

                bool enteredCalled = false;
                bridge.OnExecutionLifeResetExiting += _ => throw new InvalidOperationException("exit-boom");
                bridge.OnExecutionLifeResetEntered += _ => enteredCalled = true;

                Assert.That(host.TryResetForNextLife(id1, out var id2), Is.True);
                Assert.That(enteredCalled, Is.True);
                Assert.That(bridge.IsExecutionActive, Is.True);
                Assert.That(bridge.ActiveIdentity, Is.EqualTo(id2));
                Assert.That(errors.Count, Is.EqualTo(1));
                Assert.That(errors[0].Message, Is.EqualTo("exit-boom"));
                bridge.Dispose();
            }

            // 2. Both Exit AND Enter throw -> combined into AggregateException!
            {
                var errors = new List<Exception>();
                var host = new EntityHost<object, object>(ex => errors.Add(ex)) { AllowRevive = true };
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(host);
                Assert.That(host.TryActivate(out var id1), Is.True);

                bridge.OnExecutionLifeResetExiting += _ => throw new InvalidOperationException("exit-err");
                bridge.OnExecutionLifeResetEntered += _ => throw new ArgumentException("enter-err");

                Assert.That(host.TryResetForNextLife(id1, out _), Is.True);
                Assert.That(errors.Count, Is.EqualTo(1));
                Assert.That(errors[0], Is.InstanceOf<AggregateException>());
                Assert.That(((AggregateException)errors[0]).InnerExceptions.Count, Is.EqualTo(2));
                bridge.Dispose();
            }

            // 3. R5-C1: Exit synchronously deactivates and reactivates G3 -> old finally MUST NOT wipe G3!
            {
                var host = new EntityHost<object, object>() { AllowRevive = true };
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(host);
                Assert.That(host.TryActivate(out var g1), Is.True);

                EntityLifecycleIdentity g3 = default;
                int enteredCalls = 0;
                bridge.OnExecutionLifeResetExiting += _ =>
                {
                    Assert.That(host.Deactivate(g1.ActivationGeneration), Is.True);
                    Assert.That(host.TryActivate(out g3), Is.True);
                };
                bridge.OnExecutionLifeResetEntered += _ => enteredCalls++;

                Assert.That(host.TryResetForNextLife(g1, out _), Is.False); // Superseded by G3
                Assert.That(enteredCalls, Is.EqualTo(0));
                Assert.That(bridge.IsExecutionActive, Is.True);
                Assert.That(bridge.ActiveIdentity, Is.EqualTo(g3));
                bridge.Dispose();
            }

            // 4. Component toggle off+on during OnExecutionLifeResetExiting must NOT prematurely fire OnExecutionActivated!
            {
                var host = new EntityHost<object, object>() { AllowRevive = true };
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: true);
                bridge.NotifyComponentEnabled();
                bridge.Bind(host);
                Assert.That(host.TryActivate(out var id1), Is.True);

                var log = new List<string>();
                bridge.OnExecutionActivated += id => log.Add($"act:{id}");
                bridge.OnExecutionLifeResetExiting += _ =>
                {
                    log.Add("exiting-start");
                    bridge.NotifyComponentDisabled();
                    bridge.NotifyComponentEnabled();
                    log.Add("exiting-end");
                };
                bridge.OnExecutionLifeResetEntered += id => log.Add($"entered:{id}");

                Assert.That(host.TryResetForNextLife(id1, out var id2), Is.True);
                Assert.That(bridge.IsExecutionActive, Is.True);
                Assert.That(bridge.ActiveIdentity, Is.EqualTo(id2));
                CollectionAssert.AreEqual(new[] { "exiting-start", "exiting-end", $"entered:{id2}" }, log);
                bridge.Dispose();
            }
        }

        [Test]
        public void AllocationBudget_WarmedBridgeAndPumpActivateDeactivateCycle_AllocatesZeroBytes()
        {
            var host = new EntityHost<object, object>();
            var bridge = new EntityLifecycleStateMachineBridge(componentGated: true);
            var fsmHost = new SilentFsmHost();
            var pump = new StateTransitionPump<string>(fsmHost);

            bridge.OnExecutionActivated += _ => pump.ChangeState("Idle");
            bridge.OnExecutionDeactivated += _ => pump.ResetCurrentState(true);
            bridge.OnExecutionLifeResetExiting += _ => pump.ResetCurrentState(true);
            bridge.OnExecutionLifeResetEntered += _ => pump.ChangeState("Idle");

            bridge.NotifyComponentEnabled();
            bridge.Bind(host);

            // Warm up
            for (int i = 0; i < 3; i++)
            {
                host.TryActivate(out _);
                host.Deactivate();
            }

            Assert.That(() =>
            {
                host.TryActivate(out _);
                host.Deactivate();
            }, AllocIs.Not.AllocatingGCMemory());

            bridge.Dispose();
        }

        [Test]
        public void ReentrantBindOrDispose_InsideOnExecutionDeactivated_DoesNotDualSubscribeOrResurrectDisposedBridge()
        {
            // Subcase A: Bind(B) from A, OnExecutionDeactivated re-entrantly calls Bind(C) -> only C remains subscribed!
            {
                var hostA = new EntityHost<object, object>();
                var hostB = new EntityHost<object, object>();
                var hostC = new EntityHost<object, object>();
                hostA.TryActivate(out _);
                hostB.TryActivate(out _);
                hostC.TryActivate(out _);

                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(hostA);

                bool redirected = false;
                int deactivatedCount = 0;
                bridge.OnExecutionDeactivated += _ =>
                {
                    deactivatedCount++;
                    if (!redirected)
                    {
                        redirected = true;
                        bridge.Bind(hostC);
                    }
                };

                bridge.Bind(hostB);

                Assert.That(redirected, Is.True);
                Assert.That(bridge.IsBound, Is.True);
                Assert.That(bridge.IsExecutionActive, Is.True);
                Assert.That(bridge.ActiveIdentity, Is.EqualTo(hostC.CurrentIdentity));

                // Deactivating B must NOT affect C (B must never have been subscribed!).
                int beforeDeactivateB = deactivatedCount;
                hostB.Deactivate();
                Assert.That(deactivatedCount, Is.EqualTo(beforeDeactivateB));
                Assert.That(bridge.IsExecutionActive, Is.True);

                // Deactivating C deactivates cleanly.
                hostC.Deactivate();
                Assert.That(bridge.IsExecutionActive, Is.False);
                bridge.Dispose();
            }

            // Subcase B: Bind(B) from A, OnExecutionDeactivated calls Dispose() -> bridge stays disposed!
            {
                var hostA = new EntityHost<object, object>();
                var hostB = new EntityHost<object, object>();
                hostA.TryActivate(out _);
                hostB.TryActivate(out _);

                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(hostA);

                bridge.OnExecutionDeactivated += _ => bridge.Dispose();
                bridge.Bind(hostB);

                Assert.That(bridge.IsBound, Is.False);
                Assert.That(bridge.IsExecutionActive, Is.False);

                // Deactivating B must not trigger anything.
                int lateDeactivations = 0;
                bridge.OnExecutionDeactivated += _ => lateDeactivations++;
                hostB.Deactivate();
                Assert.That(lateDeactivations, Is.Zero);
            }
        }

        [Test]
        public void NestedPreventedDeath_InEarlierActivationOrLifeResetListener_PreservesSingleActivationAndTwoPhaseResetOrder()
        {
            var preventCallbacks = new PreventDeathCallbacks();

            // Subcase A: Earlier listener during TryActivate triggers prevented death -> single OnExecutionActivated, epoch == 1!
            {
                var host = new EntityHost<object, object>();
                var earlyListener = new EarlyPreventDeathListener(host, preventCallbacks, triggerOnActivate: true, triggerOnReset: false);
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);

                host.AddLifecycleListener(earlyListener);
                bridge.Bind(host);

                int activatedCount = 0;
                bridge.OnExecutionActivated += _ => activatedCount++;

                host.TryActivate(out var id1);
                Assert.That(activatedCount, Is.EqualTo(1), "Must fire OnExecutionActivated exactly once for (1,1).");
                Assert.That(bridge.ExecutionEpoch, Is.EqualTo(1u));
                Assert.That(bridge.ActiveIdentity, Is.EqualTo(id1));
                bridge.Dispose();
            }

            // Subcase B: Earlier listener during TryResetForNextLife triggers prevented death ->
            // strict ResetExiting(1,1) -> ResetEntered(1,2), NO premature Deactivated/Activated!
            {
                var host = new EntityHost<object, object>();
                var earlyListener = new EarlyPreventDeathListener(host, preventCallbacks, triggerOnActivate: false, triggerOnReset: true);
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);

                host.AddLifecycleListener(earlyListener);
                bridge.Bind(host);

                var log = new List<string>();
                bridge.OnExecutionActivated += id => log.Add($"Activated:{id.ActivationGeneration}.{id.LifeEpoch}");
                bridge.OnExecutionDeactivated += id => log.Add($"Deactivated:{id.ActivationGeneration}.{id.LifeEpoch}");
                bridge.OnExecutionLifeResetExiting += id => log.Add($"ResetExiting:{id.ActivationGeneration}.{id.LifeEpoch}");
                bridge.OnExecutionLifeResetEntered += id => log.Add($"ResetEntered:{id.ActivationGeneration}.{id.LifeEpoch}");

                host.TryActivate(out var id1);
                log.Clear();

                Assert.That(host.TryForceResetLife(id1, out var id2), Is.True);
                CollectionAssert.AreEqual(
                    new[] { $"ResetExiting:{id1.ActivationGeneration}.{id1.LifeEpoch}", $"ResetEntered:{id2.ActivationGeneration}.{id2.LifeEpoch}" },
                    log);
                Assert.That(bridge.ActiveIdentity, Is.EqualTo(id2));
                bridge.Dispose();
            }

            // Subcase C: ReevaluateExecutionState where host became inactive out-of-band and OnExecutionDeactivated unbinds
            // must hit the post-callback re-check branch cleanly with zero NRE!
            {
                var fakeHost = new SilentInactiveHost();
                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(fakeHost);
                Assert.That(bridge.IsExecutionActive, Is.True);

                fakeHost.DeactivateSilently();
                int deactivated = 0;
                bridge.OnExecutionDeactivated += _ =>
                {
                    deactivated++;
                    bridge.Unbind();
                };
                Assert.DoesNotThrow(() => bridge.ReevaluateExecutionState());
                Assert.That(deactivated, Is.EqualTo(1));
                Assert.That(bridge.IsBound, Is.False);
                bridge.Dispose();
            }
        }

        [Test]
        public void ReentrantUnbindOrBindNull_InsideOnExecutionDeactivated_AbortsOuterBind()
        {
            foreach (bool useBindNull in new[] { false, true })
            {
                var hostA = new EntityHost<object, object>();
                var hostB = new EntityHost<object, object>();
                hostA.TryActivate(out _);
                hostB.TryActivate(out _);

                var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
                bridge.Bind(hostA);
                bridge.OnExecutionDeactivated += _ =>
                {
                    if (useBindNull) bridge.Bind(null);
                    else bridge.Unbind();
                };

                bridge.Bind(hostB);

                Assert.That(bridge.IsBound, Is.False, $"useBindNull={useBindNull}: outer Bind(B) must abort when callback unbinds.");
                Assert.That(bridge.IsExecutionActive, Is.False);

                int lateDeactivations = 0;
                bridge.OnExecutionDeactivated += _ => lateDeactivations++;
                hostB.Deactivate();
                Assert.That(lateDeactivations, Is.Zero, "Host B must never have been subscribed.");
                bridge.Dispose();
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void EarlierListenerCallingNotifyEnabledOrReevaluate_DuringLifeReset_PreservesTwoPhaseResetOrder(bool componentGated)
        {
            var host = new EntityHost<object, object>();
            var bridge = new EntityLifecycleStateMachineBridge(componentGated: componentGated);
            if (componentGated) bridge.NotifyComponentEnabled();

            var early = new EarlyReevaluateOnResetListener(bridge);
            host.AddLifecycleListener(early);
            bridge.Bind(host);

            var log = new List<string>();
            bridge.OnExecutionActivated += id => log.Add($"Activated:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionDeactivated += id => log.Add($"Deactivated:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionLifeResetExiting += id => log.Add($"ResetExiting:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionLifeResetEntered += id => log.Add($"ResetEntered:{id.ActivationGeneration}.{id.LifeEpoch}");

            host.TryActivate(out var id1);
            log.Clear();

            Assert.That(host.TryForceResetLife(id1, out var id2), Is.True);
            CollectionAssert.AreEqual(
                new[] { $"ResetExiting:{id1.ActivationGeneration}.{id1.LifeEpoch}", $"ResetEntered:{id2.ActivationGeneration}.{id2.LifeEpoch}" },
                log,
                "Earlier listener invoking NotifyComponentEnabled/ReevaluateExecutionState during LifeReset must not skip two-phase reset.");
            bridge.Dispose();
        }

        [Test]
        public void SameHostBindAfterComponentDisabled_InsideResetExiting_ClearsOldActiveIdentityAndNeverDoubleExits()
        {
            var host = new EntityHost<object, object>();
            var bridge = new EntityLifecycleStateMachineBridge(componentGated: true);
            bridge.NotifyComponentEnabled();
            bridge.Bind(host);
            host.TryActivate(out var id1);

            var exited = new List<EntityLifecycleIdentity>();
            bool triggered = false;
            bridge.OnExecutionLifeResetExiting += id =>
            {
                exited.Add(id);
                if (!triggered)
                {
                    triggered = true;
                    bridge.NotifyComponentDisabled();
                    bridge.Bind(host);
                }
            };

            Assert.That(host.TryForceResetLife(id1, out var id2), Is.True);
            Assert.That(bridge.IsExecutionActive, Is.False);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(default(EntityLifecycleIdentity)),
                "Old identity (1,1) must be cleared when disabled + same-host Bind takes ownership during ResetExiting.");

            Assert.That(host.TryForceResetLife(id2, out var id3), Is.True);
            CollectionAssert.AreEqual(new[] { id1, id3 }, exited,
                "Subsequent LifeReset must never re-exit stale (1,1).");
            bridge.Dispose();
        }

        [TestCase(false, true)]
        [TestCase(false, false)]
        [TestCase(true, true)]
        [TestCase(true, false)]
        public void EarlierListenerKillingNewLifeDuringLifeReset_RevokesOldExecutionOnceAndNeverLeaksStaleIdentity(
            bool componentGated,
            bool triggerConfirmedDeath)
        {
            var host = new EntityHost<object, object>();
            var bridge = new EntityLifecycleStateMachineBridge(componentGated: componentGated);
            if (componentGated) bridge.NotifyComponentEnabled();

            var earlyKiller = new EarlyKillOnResetListener(host, triggerConfirmedDeath);
            host.AddLifecycleListener(earlyKiller);
            bridge.Bind(host);

            var events = new List<string>();
            var fsmLog = new List<string>();
            var fsmHost = new RecordingFsmHost(fsmLog);
            var pump = new StateTransitionPump<string>(fsmHost);

            bridge.OnExecutionActivated += id =>
            {
                events.Add($"Activated:{id.ActivationGeneration}.{id.LifeEpoch}");
                pump.ChangeState("Idle");
            };
            bridge.OnExecutionDeactivated += id =>
            {
                events.Add($"Deactivated:{id.ActivationGeneration}.{id.LifeEpoch}");
                pump.ResetCurrentState(true);
            };
            bridge.OnExecutionLifeResetExiting += id =>
            {
                events.Add($"ResetExiting:{id.ActivationGeneration}.{id.LifeEpoch}");
                pump.ResetCurrentState(true);
            };
            bridge.OnExecutionLifeResetEntered += id =>
            {
                events.Add($"ResetEntered:{id.ActivationGeneration}.{id.LifeEpoch}");
                pump.ChangeState("Idle");
            };
            bridge.OnExecutionLifeTerminated += (id, outcome) =>
            {
                events.Add($"Terminated:{id.ActivationGeneration}.{id.LifeEpoch}:{outcome}");
            };

            Assert.That(host.TryActivate(out var id1), Is.True);
            Assert.That(bridge.IsExecutionActive, Is.True);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(id1));
            Assert.That(pump.CurrentState, Is.EqualTo("Idle"));
            uint epochBeforeReset = bridge.ExecutionEpoch;
            events.Clear();
            fsmLog.Clear();

            // Earlier listener kills (1,2) during DispatchLifeReset -> ResetLife returns false because (1,2) is no longer Active.
            Assert.That(host.TryForceResetLife(id1, out _), Is.False);
            Assert.That(host.CurrentIdentity, Is.EqualTo(new EntityLifecycleIdentity(1u, 2u)));
            Assert.That(host.Phase, Is.EqualTo(triggerConfirmedDeath ? EntityLifecyclePhase.ConfirmedDead : EntityLifecyclePhase.SilentTerminated));

            // Bridge must have cleanly revoked (1,1) ONCE, bumped ExecutionEpoch, exited Idle ONCE,
            // cleared ActiveIdentity, and NOT forwarded Terminated(1,2) for an unentered life.
            Assert.That(bridge.IsExecutionActive, Is.False);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(default(EntityLifecycleIdentity)));
            Assert.That(bridge.ExecutionEpoch, Is.GreaterThan(epochBeforeReset));
            Assert.That(pump.CurrentState, Is.Null);
            CollectionAssert.AreEqual(new[] { "Deactivated:1.1" }, events);
            CollectionAssert.AreEqual(new[] { "Exit:Idle" }, fsmLog);

            // Repeated ReevaluateExecutionState() must remain idempotent and never resurrect or re-exit.
            uint epochAfterRevoke = bridge.ExecutionEpoch;
            bridge.ReevaluateExecutionState();
            bridge.ReevaluateExecutionState();
            bridge.ReevaluateExecutionState();
            Assert.That(bridge.IsExecutionActive, Is.False);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(default(EntityLifecycleIdentity)));
            Assert.That(bridge.ExecutionEpoch, Is.EqualTo(epochAfterRevoke));
            CollectionAssert.AreEqual(new[] { "Deactivated:1.1" }, events);

            // Subsequent host deactivation must NOT fire a duplicate/mismatched Deactivated(1,2).
            Assert.That(host.Deactivate(), Is.True);
            CollectionAssert.AreEqual(new[] { "Deactivated:1.1" }, events);
            CollectionAssert.AreEqual(new[] { "Exit:Idle" }, fsmLog);
            bridge.Dispose();
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ReentrantBindToNewHost_InsideStaleLifeRevocationDuringLifeResetDeath_PreservesNewBinding(bool triggerConfirmedDeath)
        {
            var hostA = new EntityHost<object, object>();
            var hostB = new EntityHost<object, object>();
            Assert.That(hostB.TryActivate(out var hostBId), Is.True);

            var bridge = new EntityLifecycleStateMachineBridge(componentGated: false);
            hostA.AddLifecycleListener(new EarlyKillOnResetListener(hostA, triggerConfirmedDeath));
            bridge.Bind(hostA);
            Assert.That(hostA.TryActivate(out var idA1), Is.True);

            int deactivatedCount = 0;
            int terminatedCount = 0;
            bridge.OnExecutionDeactivated += _ =>
            {
                deactivatedCount++;
                if (deactivatedCount == 1)
                    bridge.Bind(hostB);
            };
            bridge.OnExecutionLifeTerminated += (_, _) => terminatedCount++;

            Assert.That(hostA.TryForceResetLife(idA1, out _), Is.False);

            Assert.That(deactivatedCount, Is.EqualTo(1));
            Assert.That(terminatedCount, Is.Zero, "Stale hostA termination must not leak after re-entrant Bind(hostB).");
            Assert.That(bridge.IsBound, Is.True);
            Assert.That(bridge.IsExecutionActive, Is.True);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(hostBId));

            // Deactivating hostA must not disturb hostB.
            Assert.That(hostA.Deactivate(), Is.True);
            Assert.That(bridge.IsExecutionActive, Is.True);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(hostBId));

            // Deactivating hostB closes hostB cleanly.
            Assert.That(hostB.Deactivate(), Is.True);
            Assert.That(bridge.IsExecutionActive, Is.False);
            Assert.That(deactivatedCount, Is.EqualTo(2));
            bridge.Dispose();
        }

        [TestCase(false, DeathAbortReason.Prevented)]
        [TestCase(false, DeathAbortReason.RecoveredBeforeDeath)]
        [TestCase(false, DeathAbortReason.Cancelled)]
        [TestCase(false, DeathAbortReason.ExceptionRollback)]
        [TestCase(true, DeathAbortReason.Prevented)]
        [TestCase(true, DeathAbortReason.RecoveredBeforeDeath)]
        [TestCase(true, DeathAbortReason.Cancelled)]
        [TestCase(true, DeathAbortReason.ExceptionRollback)]
        public void EarlierListenerCallingReevaluateDuringAbortedDying_InLifeReset_PreservesTwoPhaseResetOrder(
            bool componentGated,
            DeathAbortReason abortReason)
        {
            var listenerErrors = new List<Exception>();
            var host = new EntityHost<object, object>(ex => listenerErrors.Add(ex)) { AllowRevive = true };
            var bridge = new EntityLifecycleStateMachineBridge(componentGated: componentGated);
            if (componentGated) bridge.NotifyComponentEnabled();

            bool cancelNow = false;
            var callbacks = new DummyCallbacks
            {
                PreventCheck = _ =>
                {
                    if (abortReason == DeathAbortReason.Prevented)
                    {
                        bridge.ReevaluateExecutionState();
                        return true;
                    }
                    return false;
                },
                ValidCheck = _ => !cancelNow,
                BeforeDeath = (_, _) =>
                {
                    bridge.ReevaluateExecutionState();
                    if (abortReason == DeathAbortReason.Cancelled)
                        cancelNow = true;
                    else if (abortReason == DeathAbortReason.ExceptionRollback)
                        throw new InvalidOperationException("dying-rollback");
                },
                AliveAfterCheck = _ => abortReason == DeathAbortReason.RecoveredBeforeDeath
            };

            host.AddLifecycleListener(new EarlyCustomDeathOnResetListener(host, triggerEvents: true, callbacks));
            bridge.Bind(host);

            var events = new List<string>();
            bridge.OnExecutionActivated += id => events.Add($"Activated:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionDeactivated += id => events.Add($"Deactivated:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionLifeResetExiting += id => events.Add($"ResetExiting:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionLifeResetEntered += id => events.Add($"ResetEntered:{id.ActivationGeneration}.{id.LifeEpoch}");
            bridge.OnExecutionLifeTerminated += (id, outcome) => events.Add($"Terminated:{id.ActivationGeneration}.{id.LifeEpoch}:{outcome}");

            Assert.That(host.TryActivate(out var id1), Is.True);
            events.Clear();

            Assert.That(host.TryForceResetLife(id1, out var id2), Is.True);
            Assert.That(id2, Is.EqualTo(new EntityLifecycleIdentity(1u, 2u)));
            Assert.That(bridge.IsExecutionActive, Is.True);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(id2));
            CollectionAssert.AreEqual(
                new[] { "ResetExiting:1.1", "ResetEntered:1.2" },
                events,
                $"Reevaluate during Dying ({abortReason}, gated={componentGated}) must not preempt ResetExiting -> ResetEntered.");

            if (abortReason == DeathAbortReason.ExceptionRollback)
                Assert.That(listenerErrors.Count, Is.EqualTo(1));
            else
                Assert.That(listenerErrors.Count, Is.Zero);

            bridge.Dispose();
        }

        [TestCase(false)]
        [TestCase(true)]
        public void SilentDeathThrowingInOnBeforeLifeTerminated_DuringLifeReset_StillRevokesStaleExecutionAndRunsCleanup(
            bool componentGated)
        {
            var listenerErrors = new List<Exception>();
            var host = new EntityHost<object, object>(ex => listenerErrors.Add(ex));
            var bridge = new EntityLifecycleStateMachineBridge(componentGated: componentGated);
            if (componentGated) bridge.NotifyComponentEnabled();

            int postCleanupCalls = 0;
            var callbacks = new ThrowingBeforeTerminatedCallbacks(() => postCleanupCalls++);
            host.AddLifecycleListener(new EarlyCustomDeathOnResetListener(host, triggerEvents: false, callbacks));
            bridge.Bind(host);

            var events = new List<string>();
            var fsmLog = new List<string>();
            var pump = new StateTransitionPump<string>(new RecordingFsmHost(fsmLog));
            bridge.OnExecutionActivated += id =>
            {
                events.Add($"Activated:{id.ActivationGeneration}.{id.LifeEpoch}");
                pump.ChangeState("Idle");
            };
            bridge.OnExecutionDeactivated += id =>
            {
                events.Add($"Deactivated:{id.ActivationGeneration}.{id.LifeEpoch}");
                pump.ResetCurrentState(true);
            };
            bridge.OnExecutionLifeTerminated += (id, outcome) =>
            {
                events.Add($"Terminated:{id.ActivationGeneration}.{id.LifeEpoch}:{outcome}");
            };

            Assert.That(host.TryActivate(out var id1), Is.True);
            uint epochBeforeReset = bridge.ExecutionEpoch;
            events.Clear();
            fsmLog.Clear();

            Assert.That(host.TryForceResetLife(id1, out _), Is.False);
            Assert.That(host.CurrentIdentity, Is.EqualTo(new EntityLifecycleIdentity(1u, 2u)));
            Assert.That(host.Phase, Is.EqualTo(EntityLifecyclePhase.SilentTerminated));

            // Even though OnBeforeLifeTerminated threw, DispatchLifeTerminated MUST still run,
            // revoking stale (1,1) ONCE, bumping ExecutionEpoch, propagating exception, and running PostDeathCleanup.
            Assert.That(bridge.IsExecutionActive, Is.False);
            Assert.That(bridge.ActiveIdentity, Is.EqualTo(default(EntityLifecycleIdentity)));
            Assert.That(bridge.ExecutionEpoch, Is.GreaterThan(epochBeforeReset));
            Assert.That(pump.CurrentState, Is.Null);
            Assert.That(postCleanupCalls, Is.EqualTo(1));
            Assert.That(listenerErrors.Count, Is.EqualTo(1));
            Assert.That(listenerErrors[0].Message, Is.EqualTo("before-terminated-boom"));
            CollectionAssert.AreEqual(new[] { "Deactivated:1.1" }, events);
            CollectionAssert.AreEqual(new[] { "Exit:Idle" }, fsmLog);

            // Subsequent deactivation must not re-fire Deactivated.
            Assert.That(host.Deactivate(), Is.True);
            CollectionAssert.AreEqual(new[] { "Deactivated:1.1" }, events);
            bridge.Dispose();
        }

        private sealed class EarlyCustomDeathOnResetListener : IEntityLifecycleListener
        {
            private readonly EntityHost<object, object> _host;
            private readonly bool _triggerEvents;
            private readonly IEntityDeathCallbacks<object> _callbacks;
            private bool _triggered;

            public EarlyCustomDeathOnResetListener(
                EntityHost<object, object> host,
                bool triggerEvents,
                IEntityDeathCallbacks<object> callbacks)
            {
                _host = host;
                _triggerEvents = triggerEvents;
                _callbacks = callbacks;
            }

            public void OnEntityActivated(EntityLifecycleIdentity identity) { }
            public void OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason) { }
            public void OnEntityLifeReset(EntityLifecycleIdentity identity)
            {
                if (_triggered) return;
                _triggered = true;
                _host.ExecuteDeath(_host, _host, _triggerEvents, true, _callbacks);
            }
            public void OnEntityConfirmedDeath(EntityLifecycleIdentity identity) { }
            public void OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
            public void OnEntityDeactivating(EntityLifecycleIdentity closingIdentity) { }
        }

        private sealed class ThrowingBeforeTerminatedCallbacks : IEntityDeathCallbacks<object>
        {
            private readonly Action _onCleanup;
            public ThrowingBeforeTerminatedCallbacks(Action onCleanup) => _onCleanup = onCleanup;
            public bool IsExecutionStillValid(object context) => true;
            public bool TryPreventDeath(object context) => false;
            public bool CanOpenRecoveryWindow(object context) => false;
            public void InvokeBeforeDeath(object context, DeathRecoveryToken recoveryToken) { }
            public void OnPresentationBeforeConfirmation(object context) { }
            public bool IsAliveAfterBeforeDeath(object context) => false;
            public void OnConfirmedDeathLocal(object context, EntityLifecycleIdentity identity) { }
            public void OnConfirmedDeathGlobal(object context, EntityLifecycleIdentity identity) { }
            public void OnBeforeLifeTerminated(object context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome)
            {
                throw new InvalidOperationException("before-terminated-boom");
            }
            public void OnPostDeathCleanup(object context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) => _onCleanup?.Invoke();
        }

        private sealed class EarlyKillOnResetListener : IEntityLifecycleListener
        {
            private readonly EntityHost<object, object> _host;
            private readonly bool _triggerEvents;
            private readonly DummyCallbacks _callbacks = new DummyCallbacks();
            private bool _triggered;

            public EarlyKillOnResetListener(EntityHost<object, object> host, bool triggerEvents)
            {
                _host = host;
                _triggerEvents = triggerEvents;
            }

            public void OnEntityActivated(EntityLifecycleIdentity identity) { }
            public void OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason) { }
            public void OnEntityLifeReset(EntityLifecycleIdentity identity)
            {
                if (_triggered) return;
                _triggered = true;
                _host.ExecuteDeath(_host, _host, _triggerEvents, false, _callbacks);
            }
            public void OnEntityConfirmedDeath(EntityLifecycleIdentity identity) { }
            public void OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
            public void OnEntityDeactivating(EntityLifecycleIdentity closingIdentity) { }
        }

        private sealed class RecordingFsmHost : IStateTransitionHost<string>
        {
            private readonly List<string> _log;
            public RecordingFsmHost(List<string> log) => _log = log;
            public bool IsTransitionBlocked(string current) => false;
            public void ExitState(string state) => _log.Add($"Exit:{state}");
            public void EnterState(string state, bool reentry) => _log.Add($"Enter:{state}");
            public void OnStateSettled(string state) { }
            public void OnTransitionLimitReached(int limit) { }
        }

        private sealed class SilentInactiveHost : IEntityLifecycleHost
        {
            private bool _active = true;
            private EntityLifecycleIdentity _id = new EntityLifecycleIdentity(1u, 1u);
            public uint HostInstanceId => 999999u;
            public EntityLifecyclePhase Phase => _active ? EntityLifecyclePhase.Active : EntityLifecyclePhase.Inactive;
            public EntityLifecycleIdentity CurrentIdentity => _active ? _id : default;
            public uint ActivationGeneration => _active ? _id.ActivationGeneration : 0u;
            public uint LifeEpoch => _active ? _id.LifeEpoch : 0u;
            public bool IsActive => _active;
            public bool IsDying => false;
            public bool HasTerminatedCurrentLife => false;
            public bool HasConfirmedDeathInCurrentLife => false;
            public int ConfirmedDeathCountInActivation => 0;
            public bool IsRecoveryWindowOpen => false;
            public bool IsReviveFrozenBlocked => false;
            public EntityHostSnapshot CaptureSnapshot() => new EntityHostSnapshot(HostInstanceId, Phase, CurrentIdentity, false, null);
            public bool IsCurrentActivation(EntityLifecycleIdentity identity) => _active && identity.ActivationGeneration == _id.ActivationGeneration;
            public bool IsCurrentLife(EntityLifecycleIdentity identity) => _active && identity == _id;
            public bool AddLifecycleListener(IEntityLifecycleListener listener) => true;
            public bool RemoveLifecycleListener(IEntityLifecycleListener listener) => true;
            public void RegisterTeardown(Action callback) { }
            public void RegisterTeardown(IDisposable resource) { }
            public void DeactivateSilently() => _active = false;
        }

        private sealed class EarlyReevaluateOnResetListener : IEntityLifecycleListener
        {
            private readonly EntityLifecycleStateMachineBridge _bridge;
            public EarlyReevaluateOnResetListener(EntityLifecycleStateMachineBridge bridge) => _bridge = bridge;
            public void OnEntityActivated(EntityLifecycleIdentity identity) { }
            public void OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason) { }
            public void OnEntityLifeReset(EntityLifecycleIdentity identity)
            {
                _bridge.NotifyComponentEnabled();
                _bridge.ReevaluateExecutionState();
            }
            public void OnEntityConfirmedDeath(EntityLifecycleIdentity identity) { }
            public void OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
            public void OnEntityDeactivating(EntityLifecycleIdentity closingIdentity) { }
        }

        private sealed class PreventDeathCallbacks : IEntityDeathCallbacks<object>
        {
            public bool IsExecutionStillValid(object context) => true;
            public bool TryPreventDeath(object context) => true;
            public bool CanOpenRecoveryWindow(object context) => false;
            public void InvokeBeforeDeath(object context, DeathRecoveryToken recoveryToken) { }
            public void OnPresentationBeforeConfirmation(object context) { }
            public bool IsAliveAfterBeforeDeath(object context) => false;
            public void OnConfirmedDeathLocal(object context, EntityLifecycleIdentity identity) { }
            public void OnConfirmedDeathGlobal(object context, EntityLifecycleIdentity identity) { }
            public void OnBeforeLifeTerminated(object context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
            public void OnPostDeathCleanup(object context, EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
        }

        private sealed class EarlyPreventDeathListener : IEntityLifecycleListener
        {
            private readonly EntityHost<object, object> _host;
            private readonly IEntityDeathCallbacks<object> _callbacks;
            private readonly bool _triggerOnActivate;
            private readonly bool _triggerOnReset;
            private bool _triggered;

            public EarlyPreventDeathListener(
                EntityHost<object, object> host,
                IEntityDeathCallbacks<object> callbacks,
                bool triggerOnActivate,
                bool triggerOnReset)
            {
                _host = host;
                _callbacks = callbacks;
                _triggerOnActivate = triggerOnActivate;
                _triggerOnReset = triggerOnReset;
            }

            public void OnEntityActivated(EntityLifecycleIdentity identity)
            {
                if (_triggerOnActivate && !_triggered)
                {
                    _triggered = true;
                    _host.ExecuteDeath(_host, _host, true, true, _callbacks);
                }
            }

            public void OnEntityLifeReset(EntityLifecycleIdentity identity)
            {
                if (_triggerOnReset && !_triggered)
                {
                    _triggered = true;
                    _host.ExecuteDeath(_host, _host, true, true, _callbacks);
                }
            }

            public void OnEntityDeathAborted(EntityLifecycleIdentity identity, DeathAbortReason reason) { }
            public void OnEntityConfirmedDeath(EntityLifecycleIdentity identity) { }
            public void OnEntityLifeTerminated(EntityLifecycleIdentity identity, DeathLifecycleOutcome outcome) { }
            public void OnEntityDeactivating(EntityLifecycleIdentity closingIdentity) { }
        }

        private sealed class SilentFsmHost : IStateTransitionHost<string>
        {
            public bool IsTransitionBlocked(string current) => false;
            public void ExitState(string state) { }
            public void EnterState(string state, bool reentry) { }
            public void OnStateSettled(string state) { }
            public void OnTransitionLimitReached(int limit) { }
        }
    }
}
