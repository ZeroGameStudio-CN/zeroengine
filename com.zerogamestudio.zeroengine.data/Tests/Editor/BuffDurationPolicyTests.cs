using System;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.BuffSystem;
using ZeroEngine.BuffSystem.Runtime;
using ZeroEngine.StatSystem;

namespace ZeroEngine.Tests.Data
{
    [TestFixture]
    [Category("Unit")]
    public sealed class BuffDurationPolicyTests
    {
        private BuffData _finiteBuff;
        private BuffData _permanentBuff;
        private GameObject _host;
        private BuffReceiver _receiver;

        [SetUp]
        public void SetUp()
        {
            _finiteBuff = ScriptableObject.CreateInstance<BuffData>();
            _finiteBuff.BuffId = "test_timestop";
            _finiteBuff.Duration = 3f;
            _finiteBuff.MaxStacks = 1;
            _finiteBuff.StackMode = BuffStackMode.Refresh;
            _finiteBuff.RefreshOnAddStack = true;

            _permanentBuff = ScriptableObject.CreateInstance<BuffData>();
            _permanentBuff.BuffId = "test_permanent";
            _permanentBuff.Duration = 0f;
            _permanentBuff.MaxStacks = 1;
            _permanentBuff.StackMode = BuffStackMode.Refresh;

            _host = new GameObject("BuffDurationPolicyTests_Host");
            _receiver = _host.AddComponent<BuffReceiver>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_host != null) UnityEngine.Object.DestroyImmediate(_host);
            if (_finiteBuff != null) UnityEngine.Object.DestroyImmediate(_finiteBuff);
            if (_permanentBuff != null) UnityEngine.Object.DestroyImmediate(_permanentBuff);
        }

        [Test]
        public void BuffClock_ResolveDuration_HandlesAllExplicitPolicies_WithoutRemultiplyingExisting()
        {
            // Remaining 8s (already settled), incoming 3s * 2x modifier = 6s.
            Assert.That(BuffClock.ResolveDuration(8f, 6f, hasExisting: true, BuffDurationPolicy.Extend), Is.EqualTo(14f));
            Assert.That(BuffClock.ResolveDuration(8f, 6f, hasExisting: true, BuffDurationPolicy.Max), Is.EqualTo(8f));
            Assert.That(BuffClock.ResolveDuration(8f, 6f, hasExisting: true, BuffDurationPolicy.Replace), Is.EqualTo(6f));
            Assert.That(BuffClock.ResolveDuration(8f, 10f, hasExisting: true, BuffDurationPolicy.Max), Is.EqualTo(10f));
        }

        [Test]
        public void BuffClock_ResolveDuration_FirstGrantUsesSettledIncoming_AndDefaultPreservesHostFallback()
        {
            Assert.That(BuffClock.ResolveDuration(0f, 5f, hasExisting: false, BuffDurationPolicy.Default), Is.EqualTo(5f));
            Assert.That(BuffClock.ResolveDuration(0f, 5f, hasExisting: false, BuffDurationPolicy.Extend), Is.EqualTo(5f));
            Assert.That(BuffClock.ResolveDuration(4f, 2f, hasExisting: true, BuffDurationPolicy.Default, defaultExistingRemaining: 9f), Is.EqualTo(9f));
            Assert.That(BuffClock.ResolveDuration(4f, 2f, hasExisting: true, BuffDurationPolicy.Default), Is.EqualTo(4f));
        }

        [Test]
        public void BuffClock_ResolveDuration_RejectsInvalidAndOverflowInputs()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => BuffClock.ResolveDuration(1f, -1f, true, BuffDurationPolicy.Extend));
            Assert.Throws<ArgumentOutOfRangeException>(() => BuffClock.ResolveDuration(1f, float.NaN, true, BuffDurationPolicy.Extend));
            Assert.Throws<ArgumentOutOfRangeException>(() => BuffClock.ResolveDuration(float.PositiveInfinity, 1f, true, BuffDurationPolicy.Extend));
            Assert.Throws<ArgumentOutOfRangeException>(() => BuffClock.ResolveDuration(1f, 1f, true, (BuffDurationPolicy)99));
            Assert.Throws<OverflowException>(() => BuffClock.ResolveDuration(float.MaxValue, float.MaxValue, true, BuffDurationPolicy.Extend));

            Assert.IsFalse(BuffClock.TryResolveDuration(float.MaxValue, float.MaxValue, true, BuffDurationPolicy.Extend, float.NaN, out _));
            Assert.IsFalse(BuffGrantDurationSpec.TryCreate(-0.5f, BuffDurationPolicy.Extend, out _));
            Assert.IsFalse(BuffGrantDurationSpec.TryCreate(float.PositiveInfinity, BuffDurationPolicy.Replace, out _));
        }

        [Test]
        public void BuffReceiver_AddBuff_AppliesInitialDurationBeforeAppliedEvent()
        {
            float observedRemainingOnApplied = -1f;
            _receiver.OnBuffApplied += h => observedRemainingOnApplied = h.RemainingTime;

            var handler = _receiver.AddBuff(_finiteBuff, 1, new BuffGrantDurationSpec(5f, BuffDurationPolicy.Extend));

            Assert.That(observedRemainingOnApplied, Is.EqualTo(5f));
            Assert.That(handler.RemainingTime, Is.EqualTo(5f));
            Assert.That(handler.TotalDuration, Is.EqualTo(5f));
            Assert.That(handler.HasFiniteDuration, Is.True);
        }

        [Test]
        public void BuffReceiver_ExtendMaxReplace_FullStacksUpdatesDurationAndRevisionCleanly()
        {
            int refreshedEvents = 0;
            _receiver.OnBuffChanged += args =>
            {
                if (args.EventType == BuffEventType.Refreshed) refreshedEvents++;
            };

            var handler = _receiver.AddBuff(_finiteBuff, 1, new BuffGrantDurationSpec(4f, BuffDurationPolicy.Extend));
            int revAfterApply = handler.DurationRevision;

            handler.Tick(1.5f);
            Assert.That(handler.RemainingTime, Is.EqualTo(2.5f).Within(0.0001f));
            Assert.That(handler.TotalDuration, Is.EqualTo(4f).Within(0.0001f));
            Assert.That(handler.DurationRevision, Is.EqualTo(revAfterApply), "Tick must not increment DurationRevision.");

            // Extend at full stacks (MaxStacks=1): 2.5 + 3.0 = 5.5, total = 1.5 + 5.5 = 7.0
            _receiver.AddBuff(_finiteBuff, 1, new BuffGrantDurationSpec(3f, BuffDurationPolicy.Extend));
            Assert.That(handler.CurrentStacks, Is.EqualTo(1));
            Assert.That(handler.RemainingTime, Is.EqualTo(5.5f).Within(0.0001f));
            Assert.That(handler.TotalDuration, Is.EqualTo(7f).Within(0.0001f));
            Assert.That(handler.DurationRevision, Is.EqualTo(revAfterApply + 1));
            Assert.That(refreshedEvents, Is.EqualTo(1));

            // Max with shorter duration (2.0 < 5.5): no change, no revision bump, no refresh event
            _receiver.AddBuff(_finiteBuff, 1, new BuffGrantDurationSpec(2f, BuffDurationPolicy.Max));
            Assert.That(handler.RemainingTime, Is.EqualTo(5.5f).Within(0.0001f));
            Assert.That(handler.DurationRevision, Is.EqualTo(revAfterApply + 1));
            Assert.That(refreshedEvents, Is.EqualTo(1));

            // Replace with shorter duration (2.0): updates remaining, bumps revision, total stays >= remaining
            _receiver.AddBuff(_finiteBuff, 1, new BuffGrantDurationSpec(2f, BuffDurationPolicy.Replace));
            Assert.That(handler.RemainingTime, Is.EqualTo(2f).Within(0.0001f));
            Assert.That(handler.TotalDuration, Is.EqualTo(3.5f).Within(0.0001f));
            Assert.That(handler.DurationRevision, Is.EqualTo(revAfterApply + 2));
            Assert.That(refreshedEvents, Is.EqualTo(2));
        }

        [Test]
        public void BuffReceiver_ExplicitPolicyOnPermanentBuff_ThrowsWithoutMutatingStacks()
        {
            _permanentBuff.StackMode = BuffStackMode.Replace;
            var handler = _receiver.AddBuff(_permanentBuff, 1);
            Assert.That(handler.HasFiniteDuration, Is.False);

            Assert.Throws<InvalidOperationException>(() =>
                _receiver.AddBuff(_permanentBuff, 1, new BuffGrantDurationSpec(3f, BuffDurationPolicy.Extend)));
            Assert.That(handler.CurrentStacks, Is.EqualTo(1));
            Assert.That(handler.HasFiniteDuration, Is.False);
        }

        [Test]
        public void BuffHandler_PermanentBuffWithOverrideDuration_TicksDownToExpiry()
        {
            var handler = _receiver.AddBuff(_permanentBuff, 1, new BuffGrantDurationSpec(2f, BuffDurationPolicy.Default));
            Assert.That(handler.HasFiniteDuration, Is.True);
            handler.Tick(1f);
            Assert.That(handler.RemainingTime, Is.EqualTo(1f).Within(0.0001f));
            handler.Tick(1.1f);
            Assert.That(handler.IsExpired, Is.True);
            Assert.That(_receiver.HasBuff(_permanentBuff.BuffId), Is.False);
            Assert.That(handler.TotalDuration, Is.EqualTo(2f).Within(0.0001f), "Expiry overshoot must not inflate TotalDuration.");
        }

        [Test]
        public void BuffReceiver_AtomicValidation_LeavesNoOrphanOnInvalidFirstGrant_AndUsesSingleIncoming()
        {
            var badBuff = ScriptableObject.CreateInstance<BuffData>();
            badBuff.BuffId = "bad_nan";
            badBuff.Duration = float.NaN;
            badBuff.MaxStacks = 1;
            try
            {
                Assert.Throws<ArgumentOutOfRangeException>(() =>
                    _receiver.AddBuff(badBuff, 1, new BuffGrantDurationSpec(0f, BuffDurationPolicy.Extend)));
                Assert.That(_receiver.HasBuff("bad_nan"), Is.False, "Failed first grant must not leave a 0-stack orphan.");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(badBuff);
            }

            // Same BuffId, different BuffData instances: incoming duration must be settled once from incoming data.
            var first = ScriptableObject.CreateInstance<BuffData>();
            first.BuffId = "shared_id";
            first.Duration = 2e38f;
            first.MaxStacks = 2;
            var second = ScriptableObject.CreateInstance<BuffData>();
            second.BuffId = "shared_id";
            second.Duration = 1e38f;
            second.MaxStacks = 2;
            try
            {
                var h = _receiver.AddBuff(first, 1);
                _receiver.AddBuff(second, 1, new BuffGrantDurationSpec(0f, BuffDurationPolicy.Extend));
                Assert.That(h.RemainingTime, Is.EqualTo(3e38f).Within(1e33f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void BuffHandler_Legacy270Compat_OverrideZeroOnFiniteExpires_AndPermanentNoRefreshStaysPermanent()
        {
            var finiteHandler = new BuffHandler(_finiteBuff, targetStats: null);
            finiteHandler.AddStacks(1);
            int revBeforeSame = finiteHandler.DurationRevision;
            finiteHandler.OverrideDuration(finiteHandler.RemainingTime);
            Assert.That(finiteHandler.DurationRevision, Is.EqualTo(revBeforeSame), "No-op OverrideDuration must not bump revision.");

            finiteHandler.OverrideDuration(0f);
            Assert.That(finiteHandler.HasFiniteDuration, Is.True);
            finiteHandler.Tick(0.016f);
            Assert.That(finiteHandler.IsExpired, Is.True, "2.7.0 compat: finite Buff with OverrideDuration(0) must expire on next Tick.");

            // Permanent Buff with StackMode.Stack & RefreshOnAddStack=false + Default override must not become 0-remaining bomb
            _permanentBuff.StackMode = BuffStackMode.Stack;
            _permanentBuff.MaxStacks = 3;
            _permanentBuff.RefreshOnAddStack = false;
            var perm = _receiver.AddBuff(_permanentBuff, 1);
            _receiver.AddBuff(_permanentBuff, 1, new BuffGrantDurationSpec(5f, BuffDurationPolicy.Default));
            perm.Tick(0.1f);
            Assert.That(perm.IsExpired, Is.False);
            Assert.That(perm.HasFiniteDuration, Is.False);
            Assert.That(perm.CurrentStacks, Is.EqualTo(2));

            // Permanent Buff with StackMode.Replace & RefreshOnAddStack=false + Default override must also stay permanent (no 0-remaining expiry)
            _receiver.RemoveBuff(_permanentBuff.BuffId);
            _permanentBuff.StackMode = BuffStackMode.Replace;
            _permanentBuff.RefreshOnAddStack = false;
            var permReplace = _receiver.AddBuff(_permanentBuff, 1);
            _receiver.AddBuff(_permanentBuff, 1, new BuffGrantDurationSpec(5f, BuffDurationPolicy.Default));
            permReplace.Tick(0.1f);
            Assert.That(permReplace.IsExpired, Is.False);
            Assert.That(permReplace.HasFiniteDuration, Is.False);
            Assert.That(permReplace.CurrentStacks, Is.EqualTo(1));

            // Permanent Buff with StackMode.Replace & RefreshOnAddStack=true + Default override refreshes to 5s finite countdown
            _permanentBuff.RefreshOnAddStack = true;
            _receiver.AddBuff(_permanentBuff, 1, new BuffGrantDurationSpec(5f, BuffDurationPolicy.Default));
            Assert.That(permReplace.HasFiniteDuration, Is.True);
            Assert.That(permReplace.RemainingTime, Is.EqualTo(5f).Within(0.0001f));
        }

        [Test]
        public void BuffReceiver_ReplaceStackReductionWithShorterMax_StillEmitsUnstackedEvent()
        {
            _finiteBuff.StackMode = BuffStackMode.Replace;
            _finiteBuff.MaxStacks = 5;
            var events = new System.Collections.Generic.List<BuffEventType>();
            _receiver.OnBuffChanged += args => events.Add(args.EventType);

            var handler = _receiver.AddBuff(_finiteBuff, 3, new BuffGrantDurationSpec(10f, BuffDurationPolicy.Default));
            events.Clear();

            // Replace 3 -> 1 stacks with Max(10, 2) = 10 (unchanged duration): must emit Unstacked!
            _receiver.AddBuff(_finiteBuff, 1, new BuffGrantDurationSpec(2f, BuffDurationPolicy.Max));
            Assert.That(handler.CurrentStacks, Is.EqualTo(1));
            Assert.That(events, Is.EqualTo(new[] { BuffEventType.Unstacked }));

            // Replace override equal to current RemainingTime updates base duration and returns true without bumping revision
            int revBefore = handler.DurationRevision;
            bool changed = handler.ApplyDurationPolicy(new BuffGrantDurationSpec(10f, BuffDurationPolicy.Replace), hasExisting: true);
            Assert.That(changed, Is.False);
            handler.Tick(2f); // remaining = 8f, base = 10f
            changed = handler.ApplyDurationPolicy(new BuffGrantDurationSpec(8f, BuffDurationPolicy.Replace), hasExisting: true);
            Assert.That(changed, Is.True, "Base duration override changed from 10f to 8f.");
            Assert.That(handler.DurationRevision, Is.EqualTo(revBefore), "Deadline did not change so DurationRevision must stay stable.");
        }
    }
}
