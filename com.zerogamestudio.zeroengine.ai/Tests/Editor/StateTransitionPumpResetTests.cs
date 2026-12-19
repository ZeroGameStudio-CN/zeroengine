using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.FSM;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.AI.Tests
{
    public sealed class StateTransitionPumpResetTests
    {
        private sealed class TestState
        {
            public TestState(string name) => Name = name;
            public string Name { get; }
            public bool Frozen { get; set; }
        }

        private sealed class TestHost : IStateTransitionHost<TestState>, IStateTransitionEntryFailureHost<TestState>
        {
            public readonly List<string> Events = new List<string>();
            public Func<TestState, bool> BlockedOverride;
            public Action<TestState> Exiting;
            public Action<TestState, bool> Entering;
            public Action<TestState> Settled;
            public Action<int> LimitReached;
            public Action<TestState> Failed;

            public bool IsTransitionBlocked(TestState current)
            {
                return BlockedOverride != null ? BlockedOverride(current) : current.Frozen;
            }

            public void ExitState(TestState state)
            {
                Events.Add("exit " + state.Name);
                Exiting?.Invoke(state);
            }

            public void EnterState(TestState state, bool reentry)
            {
                Events.Add((reentry ? "reenter " : "enter ") + state.Name);
                Entering?.Invoke(state, reentry);
            }

            public void OnStateSettled(TestState state)
            {
                Events.Add("settle " + (state != null ? state.Name : "<null>"));
                Settled?.Invoke(state);
            }

            public void OnTransitionLimitReached(int limit)
            {
                Events.Add("limit " + limit);
                LimitReached?.Invoke(limit);
            }

            public void OnStateEntryFailed(TestState state)
            {
                Events.Add("failed " + state.Name);
                Failed?.Invoke(state);
            }
        }

        [TestCase(NestedTransitionMode.DeferLatest)]
        [TestCase(NestedTransitionMode.Immediate)]
        public void ResetInsideAllCallbackPoints_CancelsCleanly_AndNeverDoubleExitsOrSettlesNull(NestedTransitionMode mode)
        {
            var s0 = new TestState("s0");
            var s1 = new TestState("s1");

            // 1. Reset inside ExitState(s0): s0 exited once, s1 never entered, returns Cancelled
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, mode);
                pump.ChangeState(s0);
                host.Events.Clear();
                host.Exiting = _ => pump.ResetCurrentState(true);
                var receipt = pump.ChangeState(s1, (_, _) => Assert.Fail("OnEntered must not run after Reset in Exit"));
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
                CollectionAssert.AreEqual(new[] { "exit s0" }, host.Events);
            }

            // 2. Reset inside OnEntering(s1): s1 never entered so ExitState(s1) MUST NOT run
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, mode);
                pump.ChangeState(s0);
                host.Events.Clear();
                var receipt = pump.ChangeState(s1,
                    onEntered: (_, _) => Assert.Fail("OnEntered must not run after Reset in OnEntering"),
                    onEntering: _ => pump.ResetCurrentState(true));
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
                CollectionAssert.AreEqual(new[] { "exit s0" }, host.Events);
            }

            // 3. Reset inside EnterState(s1): s1 exited once, no OnEntered, no OnStateSettled
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, mode);
                host.Entering = (_, _) => pump.ResetCurrentState(true);
                var receipt = pump.ChangeState(s1, (_, _) => Assert.Fail("OnEntered must not run after Reset in Enter"));
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
                Assert.That(pump.CurrentExecutionId, Is.Zero);
                CollectionAssert.AreEqual(new[] { "enter s1", "exit s1" }, host.Events);
            }

            // 4. Reset inside OnEntered(s1): s1 exited once, OnStateSettled(null) MUST NOT run, returns Cancelled
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, mode);
                var receipt = pump.ChangeState(s1, onEntered: (_, _) => pump.ResetCurrentState(true));
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
                CollectionAssert.AreEqual(new[] { "enter s1", "exit s1" }, host.Events);
            }

            // 5. Reset inside OnStateSettled(s1): returns Cancelled
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, mode);
                host.Settled = _ => pump.ResetCurrentState(true);
                var receipt = pump.ChangeState(s1);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
                CollectionAssert.AreEqual(new[] { "enter s1", "settle s1", "exit s1" }, host.Events);
            }

            // 6. Reset inside OnTransitionLimitReached: returns Cancelled
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, mode, transitionLimit: 1);
                host.Entering = (s, _) =>
                {
                    if (s == s0) pump.ChangeState(s1);
                };
                host.LimitReached = _ => pump.ResetCurrentState(true);
                var receipt = pump.ChangeState(s0);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
            }
        }

        [Test]
        public void DeferLatest_PostResetPendingEnqueuedInResetExit_DrainedByOutermostWithinBudget()
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest, transitionLimit: 3);
            var a = new TestState("A");
            var b = new TestState("B");
            var c = new TestState("C");

            bool resetDone = false;
            host.Entering = (state, _) =>
            {
                if (state == a && !resetDone)
                {
                    resetDone = true;
                    pump.ResetCurrentState(true);
                }
            };
            host.Exiting = state =>
            {
                if (state == a)
                {
                    // Enqueue B from inside Reset.Exit under the new cancellation epoch.
                    Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                }
            };

            var outer = pump.ChangeState(a);
            Assert.That(outer.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
            Assert.That(outer.EnteredExecutionId, Is.Zero);
            Assert.That(pump.CurrentState, Is.SameAs(b));
            Assert.That(outer.CurrentExecutionId, Is.GreaterThan(0));
            CollectionAssert.AreEqual(new[] { "enter A", "exit A", "enter B", "settle B" }, host.Events);

            // Budget limit still bounds post-reset enqueue chains.
            var host2 = new TestHost();
            var limitedPump = new StateTransitionPump<TestState>(host2, NestedTransitionMode.DeferLatest, transitionLimit: 1);
            host2.Entering = (state, _) =>
            {
                if (state == a) limitedPump.ResetCurrentState(true);
            };
            host2.Exiting = state =>
            {
                if (state == a) limitedPump.ChangeState(c);
            };
            var limitedOuter = limitedPump.ChangeState(a);
            Assert.That(limitedOuter.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
            Assert.That(limitedPump.CurrentState, Is.Null);
            Assert.That(host2.Events, Does.Contain("limit 1"));
        }

        [Test]
        public void AuthorizeCallback_AndIsTransitionBlocked_NestedTransitionsAndReset_CannotBeOverwrittenByOuter()
        {
            var s0 = new TestState("S0");
            var a = new TestState("A");
            var b = new TestState("B");
            var blockedState = new TestState("BlockedB") { Frozen = true };

            // 1. Immediate: _authorize(A) nests authorized BlockedB -> A returns Blocked, BlockedB stays untouched!
            {
                var host = new TestHost();
                StateTransitionPump<TestState> pump = null;
                pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate, 64, target =>
                {
                    if (target == a)
                    {
                        var inner = pump.ChangeState(blockedState);
                        Assert.That(inner.Status, Is.EqualTo(StateTransitionStatus.Entered));
                    }
                    return true;
                });
                var receipt = pump.ChangeState(a);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Blocked));
                Assert.That(receipt.EnteredExecutionId, Is.Zero);
                Assert.That(pump.CurrentState, Is.SameAs(blockedState));
                CollectionAssert.AreEqual(new[] { "enter BlockedB", "settle BlockedB" }, host.Events);
            }

            // 2. Immediate: _authorize(A) nests REJECTED B -> B does NOT steal ownership -> A still enters!
            {
                var host = new TestHost();
                StateTransitionPump<TestState> pump = null;
                pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate, 64, target =>
                {
                    if (target == b) return false;
                    if (target == a)
                    {
                        Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Blocked));
                    }
                    return true;
                });
                var receipt = pump.ChangeState(a);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
                Assert.That(pump.CurrentState, Is.SameAs(a));
            }

            // 3. Immediate: post-_authorize IsTransitionBlocked nests BlockedB and returns false -> A MUST still return Blocked!
            {
                var host = new TestHost();
                StateTransitionPump<TestState> pump = null;
                int blockChecks = 0;
                pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
                pump.ChangeState(s0);
                host.Events.Clear();
                host.BlockedOverride = cur =>
                {
                    if (cur.Frozen) return true;
                    blockChecks++;
                    // Second check is the post-_authorize gate.
                    if (blockChecks == 2)
                    {
                        Assert.That(pump.ChangeState(blockedState).Status, Is.EqualTo(StateTransitionStatus.Entered));
                        return false; // Lying false after switching into BlockedB must NOT let outer A proceed!
                    }
                    return false;
                };
                var receipt = pump.ChangeState(a);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Blocked));
                Assert.That(pump.CurrentState, Is.SameAs(blockedState));
                CollectionAssert.AreEqual(new[] { "exit S0", "enter BlockedB", "settle BlockedB" }, host.Events);
            }

            // 4. Entry IsTransitionBlocked nesting ResetCurrentState returns Cancelled.
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
                pump.ChangeState(s0);
                host.Events.Clear();
                host.BlockedOverride = _ =>
                {
                    pump.ResetCurrentState(true);
                    return false;
                };
                var receipt = pump.ChangeState(a);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
            }

            // 5. DeferLatest: TakePending IsTransitionBlocked nesting ResetCurrentState cancels cleanly (after confirming Deferred).
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest);
                bool queued = false;
                bool resetInTakePending = false;
                StateTransitionReceipt deferredReceipt = default;
                host.Entering = (s, _) =>
                {
                    if (s == a && !queued)
                    {
                        queued = true;
                        deferredReceipt = pump.ChangeState(b);
                    }
                };
                host.BlockedOverride = cur =>
                {
                    // Fire Reset only when TakePending inspects CurrentState == a after B was Deferred!
                    if (cur == a && deferredReceipt.Status == StateTransitionStatus.Deferred && !resetInTakePending)
                    {
                        resetInTakePending = true;
                        pump.ResetCurrentState(true);
                        return false;
                    }
                    return false;
                };
                var receipt = pump.ChangeState(a);
                Assert.That(deferredReceipt.Status, Is.EqualTo(StateTransitionStatus.Deferred), "B must actually enter pending queue before TakePending runs.");
                Assert.That(resetInTakePending, Is.True, "BlockedOverride must fire inside TryTakePending.");
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
                Assert.That(pump.CurrentState, Is.Null);
            }
        }

        [Test]
        public void OnEnteringOwnership_RejectedDoesNotSteal_AuthorizedDoesNotExitUnenteredA_AndDeferLatestDoesNotSteal()
        {
            var a = new TestState("A");
            var b = new TestState("B");

            // 1. Immediate: OnEntering(A) requests B -> _authorize(B) == false -> A still enters normally!
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate, 64, t => t != b);
                var receipt = pump.ChangeState(a,
                    onEntered: null,
                    onEntering: _ => Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Blocked)));
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
                Assert.That(pump.CurrentState, Is.SameAs(a));
                CollectionAssert.AreEqual(new[] { "enter A", "settle A" }, host.Events);
            }

            // 2. Immediate: OnEntering(A) requests B -> authorized -> B enters WITHOUT calling ExitState(A), A returns Blocked!
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
                var receipt = pump.ChangeState(a,
                    onEntered: (_, _) => Assert.Fail("A never entered, OnEntered must not fire"),
                    onEntering: _ =>
                    {
                        var inner = pump.ChangeState(b);
                        Assert.That(inner.Status, Is.EqualTo(StateTransitionStatus.Entered));
                    });
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Blocked));
                Assert.That(receipt.EnteredExecutionId, Is.Zero);
                Assert.That(pump.CurrentState, Is.SameAs(b));
                CollectionAssert.AreEqual(new[] { "enter B", "settle B" }, host.Events);
            }

            // 3. DeferLatest: OnEntering(A) enqueues B -> does NOT steal ownership -> A enters, then B enters!
            {
                var host = new TestHost();
                var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest);
                var receipt = pump.ChangeState(a,
                    onEntered: null,
                    onEntering: _ => Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Deferred)));
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
                Assert.That(receipt.EnteredExecutionId, Is.EqualTo(1));
                Assert.That(receipt.CurrentExecutionId, Is.EqualTo(2));
                Assert.That(pump.CurrentState, Is.SameAs(b));
                CollectionAssert.AreEqual(new[] { "enter A", "exit A", "enter B", "settle B" }, host.Events);
            }
        }

        private sealed class ZeroAllocHost : IStateTransitionHost<TestState>
        {
            public bool IsTransitionBlocked(TestState current) => false;
            public void ExitState(TestState state) { }
            public void EnterState(TestState state, bool reentry) { }
            public void OnStateSettled(TestState state) { }
            public void OnTransitionLimitReached(int limit) { }
        }

        [Test]
        public void AllocationBudget_WarmedPumpTransitionsAndResets_AllocateZeroBytes()
        {
            var host = new ZeroAllocHost();
            var pump = new StateTransitionPump<TestState>(host);
            var a = new TestState("A");
            var b = new TestState("B");

            // Warm up
            for (int i = 0; i < 3; i++)
            {
                pump.ChangeState(a);
                pump.ChangeState(b);
                pump.ResetCurrentState(true);
            }

            Assert.That(() =>
            {
                pump.ChangeState(a);
                pump.ChangeState(b);
                pump.ResetCurrentState(true);
            }, AllocIs.Not.AllocatingGCMemory());
        }

        [Test]
        public void DeferLatest_TryTakePendingBlockedCheckReenqueues_NeverExceedsTransitionLimit()
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest, transitionLimit: 2);
            var a = new TestState("A");
            var b = new TestState("B");
            var c = new TestState("C");

            int entries = 0;
            int limitCount = 0;
            int blockReentries = 0;
            host.Entering = (s, _) =>
            {
                entries++;
                if (s == a)
                    Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Deferred));
            };
            host.BlockedOverride = cur =>
            {
                if (cur == a && blockReentries < 10)
                {
                    blockReentries++;
                    pump.ChangeState(c);
                }
                return false;
            };
            host.LimitReached = _ => limitCount++;

            var receipt = pump.ChangeState(a);

            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.LimitReached));
            Assert.That(entries, Is.EqualTo(2), "Shared transitionLimit=2 must cap total entries at 2.");
            Assert.That(limitCount, Is.EqualTo(1));
        }

        [TestCase(NestedTransitionMode.DeferLatest)]
        [TestCase(NestedTransitionMode.Immediate)]
        public void EntryBlockedPredicateReenteringChangeState_RespectsQuotaAndNeverRecursesInfinitely(NestedTransitionMode mode)
        {
            var host = new TestHost();
            int authCount = 0;
            int limitCount = 0;
            int predicateCalls = 0;
            var s0 = new TestState("S0");
            var s1 = new TestState("S1");
            StateTransitionPump<TestState> pump = null;
            pump = new StateTransitionPump<TestState>(host, mode, transitionLimit: 1, _ =>
            {
                authCount++;
                return true;
            });

            pump.ChangeState(s0);
            authCount = 0;
            host.Events.Clear();

            host.BlockedOverride = _ =>
            {
                predicateCalls++;
                if (predicateCalls < 20)
                    pump.ChangeState(s1);
                return false;
            };
            host.LimitReached = _ => limitCount++;

            var receipt = pump.ChangeState(s1);

            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.LimitReached));
            Assert.That(authCount, Is.LessThanOrEqualTo(1), "Re-entrant entry predicate must not bypass quota.");
            Assert.That(limitCount, Is.EqualTo(1));
            Assert.That(predicateCalls, Is.LessThan(20), "Must stop via quota/guard rather than hitting test cutoff.");
        }

        [Test]
        public void DeferLatest_AuthorizeRejectsOriginalAfterEnqueuingNext_ReturnsBlockedWithZeroEnteredId()
        {
            var host = new TestHost();
            var a = new TestState("A");
            var b = new TestState("B");
            StateTransitionPump<TestState> pump = null;
            pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest, 8, target =>
            {
                if (target == a)
                {
                    Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                    return false;
                }
                return true;
            });

            var receipt = pump.ChangeState(a);

            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Blocked), "Rejected original A must not claim B's Entered receipt.");
            Assert.That(receipt.EnteredExecutionId, Is.Zero);
            Assert.That(receipt.CurrentExecutionId, Is.EqualTo(1));
            Assert.That(pump.CurrentState, Is.SameAs(b));
        }

        [Test]
        public void DeferLatest_ResetExitEnqueuesThenThrows_DoesNotLeakPendingIntoNextIndependentCall()
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest, 8);
            var a = new TestState("A");
            var b = new TestState("B");
            var c = new TestState("C");

            host.Entering = (s, _) =>
            {
                if (s == a)
                    pump.ResetCurrentState(true);
            };
            host.Exiting = s =>
            {
                if (s == a)
                {
                    Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                    throw new InvalidOperationException("reset exit boom");
                }
            };

            Assert.Throws<InvalidOperationException>(() => pump.ChangeState(a));
            host.Entering = null;
            host.Exiting = null;
            host.Events.Clear();

            var next = pump.ChangeState(c);
            Assert.That(next.Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(pump.CurrentState, Is.SameAs(c), "Stale pending B from throwing Reset.Exit must not hijack independent C.");
            CollectionAssert.AreEqual(new[] { "enter C", "settle C" }, host.Events);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void Immediate_NestedExitThrows_CleansActiveExecutionAndIsEnteringFlag(bool catchInOuterEnter)
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate);
            var a = new TestState("A");
            var b = new TestState("B");

            host.Exiting = s =>
            {
                if (s == a) throw new InvalidOperationException("exit A boom");
            };
            host.Entering = (s, _) =>
            {
                if (s != a) return;
                if (catchInOuterEnter)
                {
                    Assert.Throws<InvalidOperationException>(() => pump.ChangeState(b));
                }
                else
                {
                    pump.ChangeState(b);
                }
            };

            if (catchInOuterEnter)
            {
                var receipt = pump.ChangeState(a);
                Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
                Assert.That(receipt.CurrentExecutionId, Is.Zero);
            }
            else
            {
                Assert.Throws<InvalidOperationException>(() => pump.ChangeState(a));
            }

            Assert.That(pump.CurrentState, Is.Null);
            Assert.That(pump.CurrentExecutionId, Is.Zero);
            Assert.That(pump.IsEnteringCurrentState, Is.False);
        }

        [TestCase(0)] // _authorize
        [TestCase(1)] // post-_authorize IsTransitionBlocked
        [TestCase(2)] // EnterState
        [TestCase(3)] // OnEntered
        [TestCase(4)] // OnStateSettled
        public void DeferLatest_Limit1_ResetExitRequestingB_ConsistentlyNotifiesLimitReachedAcrossAllSites(int site)
        {
            var host = new TestHost();
            var s0 = new TestState("S0");
            var a = new TestState("A");
            var b = new TestState("B");
            int limitNotifications = 0;
            bool armReset = false;
            bool didReset = false;
            int blockCheckCount = 0;

            StateTransitionPump<TestState> pump = null;
            pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest, transitionLimit: 1, target =>
            {
                if (armReset && site == 0 && target == a && !didReset)
                {
                    didReset = true;
                    pump.ResetCurrentState(true);
                }
                return true;
            });

            pump.ChangeState(s0);
            host.Events.Clear();
            armReset = true;

            host.BlockedOverride = _ =>
            {
                blockCheckCount++;
                if (site == 1 && blockCheckCount == 2 && !didReset)
                {
                    didReset = true;
                    pump.ResetCurrentState(true);
                }
                return false;
            };
            host.Entering = (s, _) =>
            {
                if (site == 2 && s == a && !didReset)
                {
                    didReset = true;
                    pump.ResetCurrentState(true);
                }
            };
            host.Settled = s =>
            {
                if (site == 4 && s == a && !didReset)
                {
                    didReset = true;
                    pump.ResetCurrentState(true);
                }
            };
            host.Exiting = s =>
            {
                if (didReset)
                {
                    var r = pump.ChangeState(b);
                    Assert.That(r.Status, Is.EqualTo(StateTransitionStatus.LimitReached));
                }
            };
            host.LimitReached = _ => limitNotifications++;

            Action<TestState, long> onEntered = site == 3
                ? (_, _) =>
                {
                    if (!didReset)
                    {
                        didReset = true;
                        pump.ResetCurrentState(true);
                    }
                }
                : null;

            var receipt = pump.ChangeState(a, onEntered);
            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Cancelled));
            Assert.That(limitNotifications, Is.EqualTo(1), $"Site {site} must consistently notify OnTransitionLimitReached(1).");
        }

        [Test]
        public void DeferLatest_NestedBlockedCheckQueuesNewerC_OlderBDoesNotOverwriteC()
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.DeferLatest, 8);
            var a = new TestState("A");
            var b = new TestState("B");
            var c = new TestState("C");

            bool requestedB = false;
            bool requestedC = false;
            bool cEnteredCallback = false;

            host.Entering = (s, _) =>
            {
                if (s == a && !requestedB)
                {
                    requestedB = true;
                    Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                }
            };
            host.BlockedOverride = cur =>
            {
                if (cur == a && requestedB && !requestedC)
                {
                    requestedC = true;
                    Assert.That(pump.ChangeState(c, (_, _) => cEnteredCallback = true).Status, Is.EqualTo(StateTransitionStatus.Deferred));
                }
                return false;
            };

            var receipt = pump.ChangeState(a);
            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Entered));
            Assert.That(pump.CurrentState, Is.SameAs(c), "Newer deferred request C must win over older B.");
            Assert.That(cEnteredCallback, Is.True, "C's OnEntered callback must not be lost.");
            CollectionAssert.AreEqual(new[] { "enter A", "exit A", "enter C", "settle C" }, host.Events);
        }

        [Test]
        public void Immediate_LargeTransitionLimit_EntryBlockCheckReentryBoundedByDepthGuard()
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, NestedTransitionMode.Immediate, transitionLimit: 10000);
            var s0 = new TestState("S0");
            var s1 = new TestState("S1");
            pump.ChangeState(s0);
            host.Events.Clear();

            int depth = 0;
            int maxDepth = 0;
            int limitCount = 0;
            bool sawInnerLimit = false;
            host.BlockedOverride = _ =>
            {
                depth++;
                if (depth > maxDepth) maxDepth = depth;
                if (depth < 100)
                {
                    if (pump.ChangeState(s1).Status == StateTransitionStatus.LimitReached)
                        sawInnerLimit = true;
                }
                depth--;
                return false;
            };
            host.LimitReached = _ => limitCount++;

            var receipt = pump.ChangeState(s1);
            Assert.That(sawInnerLimit, Is.True, "Re-entrant entry block check must hit LimitReached at depth guard.");
            Assert.That(receipt.Status, Is.EqualTo(StateTransitionStatus.Blocked).Or.EqualTo(StateTransitionStatus.LimitReached));
            Assert.That(maxDepth, Is.LessThanOrEqualTo(16), "Immediate entry block-check recursion must be bounded independently of huge transitionLimit.");
            Assert.That(limitCount, Is.EqualTo(1));
        }

        [TestCase(NestedTransitionMode.DeferLatest)]
        [TestCase(NestedTransitionMode.Immediate)]
        public void ResetExit_HitsLimitThenThrows_ConsistentlyNotifiesLimitReached(NestedTransitionMode mode)
        {
            var host = new TestHost();
            var pump = new StateTransitionPump<TestState>(host, mode, transitionLimit: 1);
            var a = new TestState("A");
            var b = new TestState("B");
            int limitCount = 0;

            host.Entering = (s, _) =>
            {
                if (s == a) pump.ResetCurrentState(true);
            };
            host.Exiting = s =>
            {
                if (s == a)
                {
                    Assert.That(pump.ChangeState(b).Status, Is.EqualTo(StateTransitionStatus.LimitReached));
                    throw new InvalidOperationException("reset exit throw after limit");
                }
            };
            host.LimitReached = _ => limitCount++;

            Assert.Throws<InvalidOperationException>(() => pump.ChangeState(a));
            Assert.That(limitCount, Is.EqualTo(1), $"{mode}: hitting limit in throwing Reset.Exit must notify OnTransitionLimitReached once.");
        }
    }
}
