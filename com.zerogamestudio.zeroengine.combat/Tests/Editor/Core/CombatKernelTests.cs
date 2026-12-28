using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine.TestTools.Constraints;
using ZeroEngine.Combat.Core;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;

namespace ZeroEngine.Combat.Tests
{
    public sealed class CombatKernelTests
    {
        private sealed class FakeVitalSink : IDamageVitalSink, IPoiseVitalSink
        {
            public float CurrentHealth { get; set; } = 100f;
            public float MaxHealth { get; set; } = 100f;
            public float CurrentShield { get; set; }
            public float MaxShield { get; set; }
            public bool IsDying { get; set; }
            public float CurrentPoise { get; set; } = 50f;
            public float MaxPoise { get; set; } = 50f;
            public bool IsBroken { get; set; }
            public Action OnDamageHook;

            public void ApplyHeal(float amount)
            {
                CurrentHealth = Math.Min(MaxHealth, CurrentHealth + amount);
            }

            public void ApplyDamage(float amount, bool bypassShield)
            {
                float rem = amount;
                if (!bypassShield && CurrentShield > 0f)
                {
                    float absorbed = Math.Min(CurrentShield, rem);
                    CurrentShield -= absorbed;
                    rem -= absorbed;
                }
                if (rem > 0f)
                    CurrentHealth = Math.Max(0f, CurrentHealth - rem);
                OnDamageHook?.Invoke();
            }

            public void DecreasePoise(float amount)
            {
                CurrentPoise = Math.Max(0f, CurrentPoise - amount);
                if (CurrentPoise <= 0f) IsBroken = true;
            }
        }

        [Test]
        public void ImmunitySources_ReplaceRatherThanStack_AndDrainReentrantFailures()
        {
            var ledger = new DamageImmunityLedger();
            var token = new object();
            var seen = new List<bool>();
            ledger.SetSource(token, false);
            ledger.VisibleImmunityChanged += value =>
            {
                if (!value) return;
                ledger.ClearAllSources();
                ledger.SetSource(token, false);
                throw new InvalidOperationException();
            };
            ledger.VisibleImmunityChanged += seen.Add;
            Assert.Throws<InvalidOperationException>(() => ledger.SetSource(token));
            CollectionAssert.AreEqual(new[] { true, false }, seen);
            Assert.That(ledger.ActiveTokenCount, Is.EqualTo(1));
            Assert.That(ledger.IsImmune && !ledger.HasVisibleImmunity, Is.True);
            ledger.ClearSource(token);
            Assert.That(ledger.IsImmune, Is.False);
        }

        [Test]
        public void CombatCoreAssembly_HasZeroUnityNetworkOrOdinReferences()
        {
            var referenced = typeof(DamagePipeline).Assembly.GetReferencedAssemblies()
                .Select(a => a.Name)
                .ToArray();

            Assert.That(referenced.Any(n => n.StartsWith("UnityEngine", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(referenced.Any(n => n.StartsWith("UnityEditor", StringComparison.OrdinalIgnoreCase)), Is.False);
            Assert.That(referenced.Any(n => n.IndexOf("FishNet", StringComparison.OrdinalIgnoreCase) >= 0), Is.False);
            Assert.That(referenced.Any(n => n.IndexOf("Sirenix", StringComparison.OrdinalIgnoreCase) >= 0), Is.False);
            Assert.That(referenced.Any(n => n.StartsWith("POB", StringComparison.OrdinalIgnoreCase)), Is.False);
        }

        [Test]
        public void OwnershipLedgers_DodgeImmunityAndSuperArmorCycleInvalidation_WorkDeterministically()
        {
            var dodge = new DodgeOwnershipLedger(defaultDodge: false);
            int dodgeEvents = 0;
            dodge.EffectiveDodgeChanged += _ => dodgeEvents++;
            var tokA = new object();
            var tokB = new object();
            dodge.SetSource(tokA, true);
            dodge.SetSource(tokB, true);
            Assert.That(dodge.EffectiveDodge, Is.True);
            Assert.That(dodgeEvents, Is.EqualTo(1));
            dodge.ClearSource(tokA);
            Assert.That(dodge.EffectiveDodge, Is.True);
            dodge.ClearSource(tokB);
            Assert.That(dodge.EffectiveDodge, Is.False);
            Assert.That(dodgeEvents, Is.EqualTo(2));

            var immunity = new DamageImmunityLedger();
            bool lastVisible = false;
            immunity.VisibleImmunityChanged += v => lastVisible = v;
            immunity.SetSource(tokA, showVisual: false);
            Assert.That(immunity.IsImmune, Is.True);
            Assert.That(immunity.HasVisibleImmunity, Is.False);
            immunity.SetSource(tokB, showVisual: true);
            Assert.That(immunity.HasVisibleImmunity, Is.True);
            Assert.That(lastVisible, Is.True);
            immunity.ClearSource(tokB);
            Assert.That(immunity.IsImmune, Is.True);
            Assert.That(immunity.HasVisibleImmunity, Is.False);

            var armor = new SuperArmorLedger<CombatArmorLevel>(CombatArmorLevel.None);
            object invalidated = null;
            armor.AttachedSourceInvalidated += t => invalidated = t;
            var attachedTok = new object();
            armor.SetAttachedToCurrentCycle(attachedTok, CombatArmorLevel.Tier3);
            Assert.That(armor.EffectiveLevel, Is.EqualTo(CombatArmorLevel.Tier3));

            // Setting a normal source advances cycle and invalidates cycle-attached sources
            armor.SetSource(tokA, CombatArmorLevel.Tier1);
            Assert.That(invalidated, Is.SameAs(attachedTok));
            Assert.That(armor.EffectiveLevel, Is.EqualTo(CombatArmorLevel.Tier1));
            Assert.That(armor.CurrentCycle, Is.EqualTo(1));
        }

        [Test]
        public void DamagePipeline_NestedReentrantHitAndHeal_AccountsExactDirectDeltasAndFlags()
        {
            var pipeline = new DamagePipeline(new CombatActorId(42));
            var sink = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f, CurrentShield = 20f, MaxShield = 20f };
            bool nestedFired = false;
            CombatHitReceipt nestedReceipt = default;

            sink.OnDamageHook = () =>
            {
                if (nestedFired) return;
                nestedFired = true;
                var innerReq = DamageApplicationRequest.CreateDefault(15f, new CombatActorId(99));
                nestedReceipt = pipeline.Apply(innerReq, sink).Receipt;
            };

            var outerReq = DamageApplicationRequest.CreateDefault(50f, new CombatActorId(7));
            outerReq.Flags = CombatDamageFlags.Critical;
            var outerResult = pipeline.Apply(outerReq, sink);

            Assert.That(outerResult.Processed, Is.True);
            Assert.That(nestedReceipt.IsValid, Is.True);
            Assert.That(nestedReceipt.AppliedDamage, Is.EqualTo(15f).Within(0.001f));
            // Outer hit dealt 20 shield + 30 health = 50, NOT 65!
            Assert.That(outerResult.Receipt.ShieldBefore, Is.EqualTo(20f).Within(0.001f));
            Assert.That(outerResult.Receipt.ShieldAfter, Is.EqualTo(0f).Within(0.001f));
            Assert.That(outerResult.Receipt.HealthBefore, Is.EqualTo(100f).Within(0.001f));
            Assert.That(outerResult.Receipt.HealthAfter, Is.EqualTo(70f).Within(0.001f));
            Assert.That(outerResult.Receipt.AppliedDamage, Is.EqualTo(50f).Within(0.001f));
            Assert.That((outerResult.Receipt.Flags & CombatDamageFlags.ShieldBroken) != 0, Is.True);
            Assert.That(sink.CurrentHealth, Is.EqualTo(55f).Within(0.001f));
            Assert.That(pipeline.ApplicationDepth, Is.EqualTo(0));
        }

        [Test]
        public void DamagePipeline_ImmunityDodgeDestructibleAndNonFiniteGuards_BehaveFailClosed()
        {
            var pipeline = new DamagePipeline(new CombatActorId(10));
            var sink = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var tok = new object();

            // Immune without dodge produces 0-damage immune receipt
            pipeline.Immunity.SetSource(tok, showVisual: true);
            var req = DamageApplicationRequest.CreateDefault(40f, new CombatActorId(1));
            var res = pipeline.Apply(req, sink);
            Assert.That(res.Processed, Is.True);
            Assert.That(res.BlockedByImmunity, Is.True);
            Assert.That(res.Receipt.FinalDamage, Is.EqualTo(0f));
            Assert.That((res.Receipt.Flags & CombatDamageFlags.Immune) != 0, Is.True);
            Assert.That(sink.CurrentHealth, Is.EqualTo(100f));

            // Immune + dodge short-circuits completely
            pipeline.Dodge.SetSource(tok, true);
            var dodgeRes = pipeline.Apply(req, sink);
            Assert.That(dodgeRes.Processed, Is.False);
            Assert.That(dodgeRes.BlockedByDodge, Is.True);

            // Heal bypasses damage immunity
            sink.CurrentHealth = 50f;
            var healReq = DamageApplicationRequest.CreateDefault(25f, new CombatActorId(1));
            healReq.Flags = CombatDamageFlags.Heal;
            var healRes = pipeline.Apply(healReq, sink);
            Assert.That(healRes.Processed, Is.True);
            Assert.That(healRes.Receipt.AppliedHeal, Is.EqualTo(25f).Within(0.001f));
            Assert.That(sink.CurrentHealth, Is.EqualTo(75f).Within(0.001f));

            // Destructible requires weapon hit and flattens damage to 1 without crit
            pipeline.Immunity.ClearAllSources();
            pipeline.Dodge.ClearAllSources();
            var nonWeaponDest = DamageApplicationRequest.CreateDefault(99f);
            nonWeaponDest.IsDestructibleTarget = true;
            Assert.That(pipeline.Apply(nonWeaponDest, sink).Processed, Is.False);

            nonWeaponDest.Flags = CombatDamageFlags.WeaponHit | CombatDamageFlags.Critical;
            var destRes = pipeline.Apply(nonWeaponDest, sink);
            Assert.That(destRes.Processed, Is.True);
            Assert.That(destRes.Receipt.FinalDamage, Is.EqualTo(1f).Within(0.001f));
            Assert.That((destRes.Receipt.Flags & CombatDamageFlags.Critical) == 0, Is.True);

            // Non-finite final multiplier keeps pre-multiplier amount instead of NaN
            var nanMultReq = DamageApplicationRequest.CreateDefault(20f);
            nanMultReq.FinalDamageMultiplier = float.PositiveInfinity;
            var nanRes = pipeline.Apply(nanMultReq, sink);
            Assert.That(nanRes.Processed, Is.True);
            Assert.That(nanRes.Receipt.FinalDamage, Is.EqualTo(20f).Within(0.001f));
        }

        [Test]
        public void KnockBackStateMachine_2DAnd3D_DecayAirStallAndPredictionRollback()
        {
            var kb3D = new KnockBackStateMachine(KnockBackConfig.Default3D, new CombatActorId(5));
            var req = new KnockBackRequest
            {
                SourceActor = new CombatActorId(1),
                Strength = 10f,
                Direction = new CombatVector3(0.6f, 0.5f, 0.8f),
                Duration = 0.5f,
                AerialGravityScale = 2f,
                AttackArmorTier = (byte)CombatArmorLevel.Tier2,
                IsAerial = false
            };

            // Grounded 3D knockback zeroes Y while preserving XZ
            var applied = kb3D.TryApply(req, (byte)CombatArmorLevel.Tier1, false, false, isGrounded: true, now: 1.0f);
            Assert.That(applied.Accepted, Is.True);
            Assert.That(applied.AcquireAerialGravity, Is.False);
            Assert.That(applied.TargetVelocity.Y, Is.EqualTo(0f));
            Assert.That(applied.TargetVelocity.Z, Is.EqualTo(8f).Within(0.001f));

            // Continuous hits follow POB decay ramp: hit 2 uses 1.0x and primes 0.8x, hit 3 decays to 0.8x
            var snapBeforeSecond = kb3D.CapturePredictionSnapshot();
            var second = kb3D.TryApply(req, (byte)CombatArmorLevel.Tier1, false, false, isGrounded: false, now: 1.1f);
            Assert.That(second.Accepted, Is.True);
            Assert.That(second.AcquireAerialGravity, Is.True);
            Assert.That(second.Receipt.Duration, Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(kb3D.ContinuousDecay, Is.EqualTo(0.8f).Within(0.001f));

            var third = kb3D.TryApply(req, (byte)CombatArmorLevel.Tier1, false, false, isGrounded: false, now: 1.2f);
            Assert.That(third.Accepted, Is.True);
            Assert.That(third.Receipt.Duration, Is.LessThan(applied.Receipt.Duration));
            Assert.That(third.Receipt.Duration, Is.EqualTo(0.4f).Within(0.001f));
            Assert.That(kb3D.ContinuousDecay, Is.EqualTo(0.64f).Within(0.001f));

            // Prediction restore rolls back exact state
            kb3D.RestorePredictionSnapshot(snapBeforeSecond);
            Assert.That(kb3D.OwnsGravity, Is.False);
            Assert.That(kb3D.RemainingTime, Is.EqualTo(snapBeforeSecond.Remaining).Within(0.0001f));

            // Time-scale freeze blocks application & step
            Assert.That(kb3D.TryApply(req, 0, false, false, true, now: 2f, effectiveTimeScale: 0f).Accepted, Is.False);
            var frozenStep = kb3D.Step(new KnockBackStepContext(0.02f, 2f, true, CombatVector3.Zero, effectiveTimeScale: 0f));
            Assert.That(frozenStep.IsActive, Is.True);

            // Step to completion on ground
            KnockBackStepResult step = default;
            for (int i = 0; i < 40; i++)
            {
                step = kb3D.Step(new KnockBackStepContext(0.02f, 2f + i * 0.02f, true, CombatVector3.Zero, 1f));
                if (step.CompletedThisStep) break;
            }
            Assert.That(step.CompletedThisStep, Is.True);
            Assert.That(kb3D.IsActive, Is.False);

            // Wall-corner airborne stall eventually recovers instead of hanging forever
            var kb2D = new KnockBackStateMachine(KnockBackConfig.Default2D, new CombatActorId(6));
            var aerialReq = req;
            aerialReq.IsAerial = true;
            aerialReq.Duration = 0.1f;
            Assert.That(kb2D.TryApply(aerialReq, 0, false, false, isGrounded: false, now: 0f).TargetVelocity.Z, Is.EqualTo(0f));
            bool completed = false;
            for (int i = 0; i < 30; i++)
            {
                var r = kb2D.Step(new KnockBackStepContext(0.02f, i * 0.02f, isGrounded: false, CombatVector3.Zero, 1f));
                if (r.CompletedThisStep) { completed = true; break; }
            }
            Assert.That(completed, Is.True);
        }

        [Test]
        public void PoiseParryAndHitboxStates_EnforceDeduplicationCadenceAndAnticipationMath()
        {
            // Poise standalone & external sink
            var poise = new PoiseStateMachine(new CombatActorId(3), maxPoise: 30f);
            Assert.That(poise.TryApplyDamage(20f, new CombatActorId(1), null, out var p1), Is.True);
            Assert.That(p1.IsBrokenAfter, Is.False);
            Assert.That(poise.TryApplyDamage(15f, new CombatActorId(1), null, out var p2), Is.True);
            Assert.That(p2.IsBrokenAfter, Is.True);
            Assert.That(poise.TryApplyDamage(5f, new CombatActorId(1), null, out _), Is.False, "Already-broken poise ignores further hits.");

            // Parry window dedup across area contact & new window version
            var defender = new ParryWindowState(new CombatActorId(1));
            var attacker = new ParryWindowState(new CombatActorId(2));
            defender.BeginWindow(CombatParryKind.ParryWeapon, new CombatActorId(1), hitAll: false);
            attacker.BeginWindow(CombatParryKind.MeleeAttack, new CombatActorId(2), hitAll: false);
            Assert.That(defender.TryEvaluateContact(attacker, isStaying: false, usesAreaFilter: true, CombatVector3.Zero, out var pr1), Is.True);
            Assert.That(pr1.IsValid, Is.True);
            Assert.That(defender.TryEvaluateContact(attacker, isStaying: true, usesAreaFilter: true, CombatVector3.Zero, out _), Is.False,
                "Same window version must not double-trigger parry.");
            attacker.BeginWindow(CombatParryKind.MeleeAttack, new CombatActorId(2), hitAll: false);
            Assert.That(defender.TryEvaluateContact(attacker, isStaying: true, usesAreaFilter: true, CombatVector3.Zero, out _), Is.True,
                "Incremented attacker window version re-admits parry evaluation.");
            attacker.SetEnabled(false);
            Assert.That(defender.TryEvaluateContact(attacker, isStaying: false, usesAreaFilter: false, CombatVector3.Zero, out _), Is.False,
                "Disabled parry window must reject contact even without area filters.");

            // Hitbox window: per-pulse dedup, parried suppression, continuous pulse reset & per-target cadence
            var hitbox = new HitboxActivationState();
            var target = new CombatActorId(77);
            var targetB = new CombatActorId(78);
            var parriedTarget = new CombatActorId(88);
            hitbox.BeginWindow(windowDuration: 2f, continuous: true, continuousTickInterval: 0.25f);
            hitbox.MarkParried(parriedTarget);
            Assert.That(hitbox.TryAdmitTarget(parriedTarget), Is.False);
            Assert.That(hitbox.TryAdmitTarget(target), Is.True);
            Assert.That(hitbox.TryAdmitTarget(target), Is.False);
            long pulseBefore = hitbox.CurrentFeedbackId.PulseId;
            Assert.That(hitbox.Advance(0.25f, out bool ticked), Is.True);
            Assert.That(ticked, Is.True);
            Assert.That(hitbox.CurrentFeedbackId.PulseId, Is.Not.EqualTo(pulseBefore));
            Assert.That(hitbox.TryAdmitTarget(target), Is.True, "Continuous pulse must re-admit non-parried targets.");
            Assert.That(hitbox.TryAdmitTarget(parriedTarget), Is.False, "Parried targets remain suppressed across window.");

            // Multi-pulse lag spike drains cleanly without queuing hidden pulse on next tiny step
            long pulseBeforeLag = hitbox.CurrentFeedbackId.PulseId;
            Assert.That(hitbox.Advance(0.60f, out bool lagTicked), Is.True);
            Assert.That(lagTicked, Is.True);
            Assert.That(hitbox.CurrentFeedbackId.PulseId, Is.EqualTo(pulseBeforeLag + 2));
            Assert.That(hitbox.Advance(0.01f, out bool nextTinyTick), Is.True);
            Assert.That(nextTinyTick, Is.False);

            // Per-target continuous cadence (e.g. area beam) tracks targets independently
            Assert.That(hitbox.TryAdmitTargetAtTime(target, 1.00f), Is.True);
            Assert.That(hitbox.TryAdmitTargetAtTime(target, 1.10f), Is.False);
            Assert.That(hitbox.TryAdmitTargetAtTime(targetB, 1.10f), Is.True);
            Assert.That(hitbox.TryAdmitTargetAtTime(target, 1.25f), Is.True);
            Assert.That(hitbox.TryAdmitTargetAtTime(parriedTarget, 1.25f), Is.False);

            // Anticipation volume 3D travel sampling
            var vol = new AttackAnticipationVolume
            {
                SpaceMode = CombatSpaceMode.Spatial3D,
                Shape = HitboxShapeKind.Box,
                Center = new CombatVector3(0f, 1f, 0f),
                Size = new CombatVector3(2f, 2f, 4f),
                Travel = new CombatVector3(0f, 0f, 10f),
                Rotation = CombatQuaternion.Identity,
                WindupSeconds = 0f,
                TravelSeconds = 1f
            };
            Assert.That(vol.IsValid, Is.True);
            Assert.That(vol.TrySampleCenter(0.5f, out var mid), Is.True);
            Assert.That(mid.Z, Is.EqualTo(5f).Within(0.001f));
            Assert.That(vol.TrySampleCenter(1.1f, out _), Is.False);
        }

        [Test]
        public void DamagePipeline_ReentrantLethalExceptionsDistinctSinksEpochAndReceiptOrder()
        {
            // 1. Nested heal (+20) before direct damage (-15) on 10 HP => actual 15 HP, NOT lethal
            var sink1 = new FakeVitalSink { CurrentHealth = 10f, MaxHealth = 100f };
            var pipe1 = new DamagePipeline(new CombatActorId(1));
            var r1 = pipe1.Apply(
                DamageApplicationRequest.CreateDefault(15f),
                sink1,
                customApply: (dmg, _, _) =>
                {
                    var healReq = DamageApplicationRequest.CreateDefault(20f);
                    healReq.Flags = CombatDamageFlags.Heal;
                    pipe1.Apply(healReq, sink1);
                    sink1.ApplyDamage(dmg, bypassShield: true);
                });
            Assert.That(sink1.CurrentHealth, Is.EqualTo(15f).Within(0.001f));
            Assert.That((r1.Receipt.Flags & CombatDamageFlags.Lethal) == 0, Is.True);

            // 2. Nested damage (-30) before direct damage (-20) on 50 HP => actual 0 HP, outer IS lethal
            var sink2 = new FakeVitalSink { CurrentHealth = 50f, MaxHealth = 100f };
            var pipe2 = new DamagePipeline(new CombatActorId(2));
            var r2 = pipe2.Apply(
                DamageApplicationRequest.CreateDefault(20f),
                sink2,
                customApply: (dmg, _, _) =>
                {
                    pipe2.Apply(DamageApplicationRequest.CreateDefault(30f), sink2);
                    sink2.ApplyDamage(dmg, bypassShield: true);
                });
            Assert.That(sink2.CurrentHealth, Is.EqualTo(0f));
            Assert.That((r2.Receipt.Flags & CombatDamageFlags.Lethal) != 0, Is.True);

            // 3. Inner exception after -7 HP caught by outer -10 HP => outer still records exact 10 HP
            var sink3 = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var pipe3 = new DamagePipeline(new CombatActorId(3));
            var r3 = pipe3.Apply(
                DamageApplicationRequest.CreateDefault(10f),
                sink3,
                customApply: (dmg, _, _) =>
                {
                    sink3.ApplyDamage(dmg, bypassShield: true);
                    try
                    {
                        pipe3.Apply(
                            DamageApplicationRequest.CreateDefault(7f),
                            sink3,
                            customApply: (d2, _, _) =>
                            {
                                sink3.ApplyDamage(d2, bypassShield: true);
                                throw new InvalidOperationException("inner-fail");
                            });
                    }
                    catch (InvalidOperationException) { }
                });
            Assert.That(r3.Receipt.AppliedDamage, Is.EqualTo(10f).Within(0.001f));

            // 4. Reentrant distinct sink does not cross-contaminate outer sink accounting
            var sinkA = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var sinkB = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var sharedPipe = new DamagePipeline(new CombatActorId(4));
            var rA = sharedPipe.Apply(
                DamageApplicationRequest.CreateDefault(10f),
                sinkA,
                customApply: (dmg, _, _) =>
                {
                    sinkA.ApplyDamage(dmg, bypassShield: true);
                    sharedPipe.Apply(DamageApplicationRequest.CreateDefault(25f), sinkB);
                });
            Assert.That(rA.Receipt.HealthBefore, Is.EqualTo(100f).Within(0.001f));
            Assert.That(rA.Receipt.HealthAfter, Is.EqualTo(90f).Within(0.001f));

            // 5. ResetLifecycle inside callback keeps entry Epoch; reentrant HitResolved stays strictly FIFO (1 -> 2)
            var sink5 = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var pipe5 = new DamagePipeline(new CombatActorId(5));
            var sub2Order = new List<uint>();
            bool triggeredNested = false;
            pipe5.HitResolved += _ =>
            {
                if (!triggeredNested)
                {
                    triggeredNested = true;
                    pipe5.Apply(DamageApplicationRequest.CreateDefault(5f), sink5);
                }
            };
            pipe5.HitResolved += rec => sub2Order.Add(rec.ReceiptSequence);
            var r5 = pipe5.Apply(
                DamageApplicationRequest.CreateDefault(10f),
                sink5,
                beforeApply: (_, _) => pipe5.ResetLifecycle(2u));
            Assert.That(r5.Receipt.Epoch, Is.EqualTo(1u));
            Assert.That(sub2Order, Is.EqualTo(new[] { 1u, 2u }));

            // 6. Infinite DestructibleFlatDamage falls back safely to 1f
            var destReq = DamageApplicationRequest.CreateDefault(99f);
            destReq.IsDestructibleTarget = true;
            destReq.Flags = CombatDamageFlags.WeaponHit;
            destReq.DestructibleFlatDamage = float.PositiveInfinity;
            var rDest = pipe5.Apply(destReq, sink5);
            Assert.That(rDest.Receipt.FinalDamage, Is.EqualTo(1f).Within(0.001f));
        }

        [Test]
        public void OwnershipLedgers_CycleConversionOrderingAndReentrantCoalescing()
        {
            // SuperArmor: converting permanent source to attached advances cycle and invalidates old attached source
            var armor = new SuperArmorLedger<CombatArmorLevel>(CombatArmorLevel.None);
            var permA = new object();
            var attB = new object();
            var invalidated = new List<object>();
            var events = new List<string>();
            armor.AttachedSourceInvalidated += tok => { invalidated.Add(tok); events.Add("inv"); };
            armor.EffectiveLevelChanged += lvl =>
            {
                events.Add("lvl:" + lvl);
                if (lvl == CombatArmorLevel.Tier1)
                    armor.SetAttachedToCurrentCycle(attB, CombatArmorLevel.Tier2);
            };
            armor.SetSource(permA, CombatArmorLevel.Tier1);
            armor.SetAttachedToCurrentCycle(attB, CombatArmorLevel.Tier3);
            invalidated.Clear();
            events.Clear();

            int cycleBefore = armor.CurrentCycle;
            armor.SetAttachedToCurrentCycle(permA, CombatArmorLevel.Tier1);
            Assert.That(armor.CurrentCycle, Is.GreaterThan(cycleBefore));
            Assert.That(invalidated, Contains.Item(attB));
            // Invalidation fired BEFORE level change, so re-attaching attB inside EffectiveLevelChanged survived!
            Assert.That(events[0], Is.EqualTo("inv"));
            Assert.That(armor.EffectiveLevel, Is.EqualTo(CombatArmorLevel.Tier2));

            // Dodge reentrant listener clearing source never leaves subscriber with stale inverted 'true'
            var dodge = new DodgeOwnershipLedger(false);
            var tokD = new object();
            var seenSub2 = new List<bool>();
            dodge.EffectiveDodgeChanged += val => { if (val) dodge.ClearSource(tokD); };
            dodge.EffectiveDodgeChanged += val => seenSub2.Add(val);
            dodge.SetSource(tokD, true);
            Assert.That(dodge.EffectiveDodge, Is.False);
            Assert.That(seenSub2[seenSub2.Count - 1], Is.False);
        }

        [Test]
        public void KnockBackPoiseParryHitboxAndContracts_CoverAstraEdgeCases()
        {
            // 1. Aerial->Ground releases aerial gravity; 2D stall projects XY; grounded hit doesn't spend air protect; 12-hit monotonic decay
            var kb2D = new KnockBackStateMachine(KnockBackConfig.Default2D, new CombatActorId(10));
            var aerialReq = new KnockBackRequest
            {
                SourceActor = new CombatActorId(1),
                Strength = 10f,
                Direction = CombatVector3.Right,
                Duration = 0.5f,
                AerialGravityScale = 2f,
                IsAerial = true
            };
            var aRes = kb2D.TryApply(aerialReq, 0, false, false, isGrounded: false, now: 0f);
            Assert.That(aRes.AcquireAerialGravity, Is.True);
            Assert.That(kb2D.AirProtectCounter, Is.EqualTo(2));

            var groundReq = aerialReq;
            groundReq.IsAerial = false;
            var gRes = kb2D.TryApply(groundReq, 0, false, false, isGrounded: true, now: 0.1f);
            Assert.That(gRes.ReleaseAerialGravity, Is.True);
            Assert.That(kb2D.OwnsGravity, Is.False);
            Assert.That(kb2D.AirProtectCounter, Is.EqualTo(2), "Grounded hit must not spend air protect charges.");

            // Monotonic 12-hit decay (no bounce back to 0.5 at hit 11)
            float prevDur = gRes.Receipt.Duration;
            for (int hit = 3; hit <= 12; hit++)
            {
                var h = kb2D.TryApply(groundReq, 0, false, false, isGrounded: true, now: hit * 0.05f);
                Assert.That(h.Receipt.Duration, Is.LessThanOrEqualTo(prevDur + 1e-5f));
                prevDur = h.Receipt.Duration;
            }
            Assert.That(prevDur, Is.LessThan(0.1f));

            // 2D airborne stall ignores Z velocity
            var kbStall = new KnockBackStateMachine(KnockBackConfig.Default2D, new CombatActorId(11));
            var shortAerial = aerialReq;
            shortAerial.Duration = 0.1f;
            kbStall.TryApply(shortAerial, 0, false, false, isGrounded: false, now: 0f);
            bool recovered = false;
            for (int i = 0; i < 30; i++)
            {
                if (kbStall.Step(new KnockBackStepContext(0.02f, i * 0.02f, false, new CombatVector3(0f, 0f, 5f))).CompletedThisStep)
                {
                    recovered = true;
                    break;
                }
            }
            Assert.That(recovered, Is.True);

            // Prediction snapshot restores sequence + LastReceipt; CombatActorSnapshot carries decay/airProtect/stall
            var snap = kb2D.CapturePredictionSnapshot();
            var nextHit = kb2D.TryApply(groundReq, 0, false, false, isGrounded: true, now: 1f);
            kb2D.RestorePredictionSnapshot(snap);
            Assert.That(kb2D.LastReceipt, Is.EqualTo(snap.LastReceipt));
            var replayHit = kb2D.TryApply(groundReq, 0, false, false, isGrounded: true, now: 1f);
            Assert.That(replayHit.Receipt.ReceiptSequence, Is.EqualTo(nextHit.Receipt.ReceiptSequence));

            var actorSnap = new CombatActorSnapshot();
            kb2D.WriteToActorSnapshot(ref actorSnap);
            var cloneKb = new KnockBackStateMachine(KnockBackConfig.Default2D, new CombatActorId(10));
            cloneKb.RestoreFromActorSnapshot(actorSnap);
            Assert.That(cloneKb.ContinuousDecay, Is.EqualTo(kb2D.ContinuousDecay).Within(1e-5f));
            Assert.That(cloneKb.AirProtectCounter, Is.EqualTo(kb2D.AirProtectCounter));

            // 2. Poise NaN snapshot safety & Parry symmetric SetEnabled + Snapshot rollback
            var poise = new PoiseStateMachine(new CombatActorId(12), 50f);
            poise.RestoreStandaloneSnapshot(float.NaN, float.PositiveInfinity, false);
            Assert.That(float.IsNaN(poise.CurrentPoise), Is.False);
            Assert.That(poise.MaxPoise, Is.EqualTo(0f));

            var def = new ParryWindowState(new CombatActorId(1));
            var atk = new ParryWindowState(new CombatActorId(2));
            def.BeginWindow(CombatParryKind.ParryWeapon, new CombatActorId(1), false);
            atk.BeginWindow(CombatParryKind.MeleeAttack, new CombatActorId(2), false);
            var parrySnap = def.CaptureSnapshot();
            Assert.That(def.TryEvaluateContact(atk, false, true, CombatVector3.Zero, out _), Is.True);
            def.SetEnabled(false);
            def.SetEnabled(true);
            Assert.That(def.TryEvaluateContact(atk, true, true, CombatVector3.Zero, out _), Is.False,
                "Toggling defender SetEnabled without new window must preserve area dedup.");
            def.RestoreSnapshot(parrySnap);
            Assert.That(def.WindowVersion, Is.EqualTo(parrySnap.WindowVersion));
            Assert.That(def.TryEvaluateContact(atk, false, true, CombatVector3.Zero, out _), Is.True);

            // 3. FeedbackId overflow safety, wrap-safe receipt ordering, and Unity JsonUtility lossless round-trip
            var fbGen = new CombatFeedbackIdGenerator();
            fbGen.Reset(long.MaxValue, long.MaxValue);
            var wrappedFb = fbGen.CreateAttack(true);
            Assert.That(wrappedFb.IsValid, Is.True);
            Assert.That(wrappedFb.AttackId, Is.EqualTo(1L));

            Assert.That(CombatOrdering.IsNewerReceipt(1u, 1u, 1u, uint.MaxValue), Is.True);
            Assert.That(CombatOrdering.IsNewerReceipt(2u, 1u, 1u, 9999u), Is.True);
            Assert.That(CombatOrdering.IsNewerReceipt(1u, 9999u, 2u, 1u), Is.False);

            var origReceipt = new CombatHitReceipt(7u, 2u, new CombatActorId(11), new CombatActorId(22),
                50f, 40f, 100f, 60f, 10f, 10f, CombatDamageFlags.Critical,
                new CombatVector3(1f, 2f, 3f), CombatVector3.Up, wrappedFb);
            string json = UnityEngine.JsonUtility.ToJson(origReceipt);
            var roundTripped = UnityEngine.JsonUtility.FromJson<CombatHitReceipt>(json);
            Assert.That(roundTripped, Is.EqualTo(origReceipt));

            // 4. Hitbox tiny interval bounded (no infinite loop), 0.8/0.1 precision, expiry pulses, 0.3->0.4 target cadence, invalid shape/2D quat
            var hb = new HitboxActivationState();
            hb.BeginWindow(1f, continuous: true, continuousTickInterval: 1e-10f);
            Assert.That(hb.Advance(0.016f, out int tinyPulses), Is.True);
            Assert.That(tinyPulses, Is.EqualTo(16));

            hb.BeginWindow(0.8f, continuous: true, continuousTickInterval: 0.1f);
            int totalPulses = 0;
            for (int i = 0; i < 8; i++)
            {
                hb.Advance(0.1f, out int stepPulses);
                totalPulses += stepPulses;
            }
            Assert.That(totalPulses, Is.EqualTo(8), "0.8s / 0.1s must emit all 8 pulses including boundary before expiry.");
            Assert.That(hb.IsActive, Is.False);

            hb.BeginWindow(5f, continuous: true, continuousTickInterval: 0.1f);
            var tgt = new CombatActorId(55);
            Assert.That(hb.TryAdmitTargetAtTime(tgt, 0.3f), Is.True);
            Assert.That(hb.TryAdmitTargetAtTime(tgt, 0.4f), Is.True, "0.4f - 0.3f must not suffer float drift rejection.");

            var badShapeVol = new AttackAnticipationVolume
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Shape = (HitboxShapeKind)99,
                Size = new CombatVector3(1f, 1f, 0f),
                Rotation = CombatQuaternion.Identity
            };
            Assert.That(badShapeVol.IsValid, Is.False);

            var badQuat2DVol = new AttackAnticipationVolume
            {
                SpaceMode = CombatSpaceMode.Planar2D,
                Shape = HitboxShapeKind.Box,
                Size = new CombatVector3(1f, 1f, 0f),
                Rotation = new CombatQuaternion(0.7071068f, 0f, 0f, 0.7071068f)
            };
            Assert.That(badQuat2DVol.IsValid, Is.False);
        }

        private sealed class ReentrantPoiseSink : IPoiseVitalSink
        {
            private readonly Action onDecrease;
            public float CurrentPoise { get; private set; }
            public float MaxPoise { get; }
            public bool IsBroken => CurrentPoise <= 0f;

            public ReentrantPoiseSink(float maxPoise, Action onDecrease)
            {
                MaxPoise = maxPoise;
                CurrentPoise = maxPoise;
                this.onDecrease = onDecrease;
            }

            public void DecreasePoise(float amount)
            {
                CurrentPoise = Math.Max(0f, CurrentPoise - amount);
                onDecrease?.Invoke();
            }
        }

        private sealed class ValueEqualVitalSink : IDamageVitalSink
        {
            public float CurrentHealth { get; set; } = 100f;
            public float MaxHealth => 100f;
            public float CurrentShield { get; set; }
            public float MaxShield => 100f;
            public bool IsDying => false;
            public void ApplyHeal(float amount) => CurrentHealth += amount;
            public void ApplyDamage(float amount, bool bypassShield) => CurrentHealth = Math.Max(0f, CurrentHealth - amount);
            public override bool Equals(object obj) => obj is ValueEqualVitalSink;
            public override int GetHashCode() => 42;
        }

        [Test]
        public void AstraR2_DamagePrecisionAttributionSinksEpochFifoAndLedgers()
        {
            // 1. 10 HP: outer -1, inner -9 throws -> outer NOT lethal, exact 1 dmg
            var s1 = new FakeVitalSink { CurrentHealth = 10f, MaxHealth = 10f };
            var p1 = new DamagePipeline(new CombatActorId(1));
            var r1 = p1.Apply(DamageApplicationRequest.CreateDefault(1f), s1, customApply: (d, _, _) =>
            {
                s1.ApplyDamage(d, true);
                try
                {
                    p1.Apply(DamageApplicationRequest.CreateDefault(9f), s1, customApply: (d2, _, _) =>
                    {
                        s1.ApplyDamage(d2, true);
                        throw new InvalidOperationException("kill-throw");
                    });
                }
                catch (InvalidOperationException) { }
            });
            Assert.That((r1.Receipt.Flags & CombatDamageFlags.Lethal) == 0, Is.True);
            Assert.That(r1.Receipt.AppliedDamage, Is.EqualTo(1f).Within(1e-4f));

            // 2. Inner beforeApply empties shield -> outer NOT ShieldBroken; inner break + refill -> outer IS ShieldBroken
            var s2 = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f, CurrentShield = 10f, MaxShield = 10f };
            var p2 = new DamagePipeline(new CombatActorId(2));
            var r2a = p2.Apply(DamageApplicationRequest.CreateDefault(5f), s2, customApply: (d, _, _) =>
            {
                p2.Apply(DamageApplicationRequest.CreateDefault(0f), s2, beforeApply: (_, _) => s2.CurrentShield = 0f);
                s2.ApplyDamage(d, false);
            });
            Assert.That((r2a.Receipt.Flags & CombatDamageFlags.ShieldBroken) == 0, Is.True);

            s2.CurrentShield = 10f;
            var r2b = p2.Apply(DamageApplicationRequest.CreateDefault(10f), s2, customApply: (d, _, _) =>
            {
                p2.Apply(DamageApplicationRequest.CreateDefault(10f), s2, customApply: (d2, _, _) =>
                {
                    s2.ApplyDamage(d2, false);
                    s2.CurrentShield = 10f; // refilled inside inner before exit
                });
                s2.ApplyDamage(d, false);
            });
            Assert.That((r2b.Receipt.Flags & CombatDamageFlags.ShieldBroken) != 0, Is.True);

            // 3. Large vital pools: 2^25 and 2^54 preserve exact 1f damage and Lethal flag
            var sBig = new FakeVitalSink { CurrentHealth = 33554432f, MaxHealth = 33554432f };
            var pBig = new DamagePipeline(new CombatActorId(3));
            var rBig = pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sBig, customApply: (_, _, _) =>
            {
                pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sBig, customApply: (_, _, _) => sBig.CurrentHealth = 2f);
                pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sBig, customApply: (_, _, _) => sBig.CurrentHealth = 1f);
                sBig.CurrentHealth = 0f;
            });
            Assert.That(rBig.Receipt.AppliedDamage, Is.EqualTo(1f).Within(1e-4f));
            Assert.That((rBig.Receipt.Flags & CombatDamageFlags.Lethal) != 0, Is.True);

            var sHuge = new FakeVitalSink { CurrentHealth = 18014398509481984f, MaxHealth = 18014398509481984f };
            var rHuge = pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sHuge, customApply: (_, _, _) =>
            {
                pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sHuge, customApply: (_, _, _) => sHuge.CurrentHealth = 1073741824f);
                pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sHuge, customApply: (_, _, _) => sHuge.CurrentHealth = 64f);
                pBig.Apply(DamageApplicationRequest.CreateDefault(1f), sHuge, customApply: (_, _, _) => sHuge.CurrentHealth = 1f);
                sHuge.CurrentHealth = 0f;
            });
            Assert.That((rHuge.Receipt.Flags & CombatDamageFlags.Lethal) != 0, Is.True);
            Assert.That(rHuge.Receipt.AppliedDamage, Is.EqualTo(1f).Within(1e-4f));

            // 4. Two distinct value-equal sinks do not cross-contaminate
            var eqA = new ValueEqualVitalSink { CurrentHealth = 100f };
            var eqB = new ValueEqualVitalSink { CurrentHealth = 100f };
            var pEq = new DamagePipeline(new CombatActorId(4));
            var rEq = pEq.Apply(DamageApplicationRequest.CreateDefault(10f), eqA, customApply: (d, _, _) =>
            {
                eqA.ApplyDamage(d, true);
                pEq.Apply(DamageApplicationRequest.CreateDefault(25f), eqB);
            });
            Assert.That(rEq.Receipt.HealthAfter, Is.EqualTo(90f).Within(1e-4f));

            // 5. Cross-lifecycle ResetLifecycle + TargetActorId swap + inner hit does not corrupt outer target or regress LastReceipt
            var sLife = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var pLife = new DamagePipeline(new CombatActorId(10));
            var rLife = pLife.Apply(DamageApplicationRequest.CreateDefault(10f), sLife, beforeApply: (_, _) =>
            {
                pLife.ResetLifecycle(2u);
                pLife.TargetActorId = new CombatActorId(20);
                pLife.Apply(DamageApplicationRequest.CreateDefault(5f), sLife);
            });
            Assert.That(rLife.Receipt.Epoch, Is.EqualTo(1u));
            Assert.That(rLife.Receipt.TargetActor, Is.EqualTo(new CombatActorId(10)));
            Assert.That(pLife.LastReceipt.Epoch, Is.EqualTo(2u), "LastReceipt must not regress from Epoch 2 to Epoch 1.");

            // 6. FIFO subscriber throws after reentrant hit -> subscriber 2 still sees #1 then #2, nothing stranded
            var sFifo = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f };
            var pFifo = new DamagePipeline(new CombatActorId(6));
            var sub2 = new List<uint>();
            bool threwOnce = false;
            pFifo.HitResolved += _ =>
            {
                if (!threwOnce)
                {
                    threwOnce = true;
                    pFifo.Apply(DamageApplicationRequest.CreateDefault(5f), sFifo);
                    throw new InvalidOperationException("sub1-boom");
                }
            };
            pFifo.HitResolved += r => sub2.Add(r.ReceiptSequence);
            Assert.Throws<InvalidOperationException>(() => pFifo.Apply(DamageApplicationRequest.CreateDefault(10f), sFifo));
            Assert.That(sub2, Is.EqualTo(new[] { 1u, 2u }));

            // 7. SuperArmor stale invalidation suppressed when listener re-attaches token during level change + Dodge exception drains final false
            var sa = new SuperArmorLedger<CombatArmorLevel>(CombatArmorLevel.None);
            var permA = new object();
            var tokB = new object();
            sa.SetSource(permA, CombatArmorLevel.Tier1);
            var invList = new List<object>();
            bool converted = false;
            sa.EffectiveLevelChanged += lvl =>
            {
                if (!converted && lvl == CombatArmorLevel.Tier3)
                {
                    converted = true;
                    sa.SetAttachedToCurrentCycle(permA, CombatArmorLevel.Tier1);
                }
            };
            sa.EffectiveLevelChanged += _ =>
            {
                if (converted)
                    sa.SetAttachedToCurrentCycle(tokB, CombatArmorLevel.Tier2);
            };
            sa.AttachedSourceInvalidated += tok => invList.Add(tok);
            sa.SetAttachedToCurrentCycle(tokB, CombatArmorLevel.Tier3);
            Assert.That(sa.EffectiveLevel, Is.EqualTo(CombatArmorLevel.Tier2));
            Assert.That(invList.Contains(tokB), Is.False, "Re-attached token must not receive stale invalidation.");

            var dodgeEx = new DodgeOwnershipLedger(false);
            var dTok = new object();
            var dSub2 = new List<bool>();
            dodgeEx.EffectiveDodgeChanged += val =>
            {
                if (val)
                {
                    dodgeEx.ClearSource(dTok);
                    throw new InvalidOperationException("dodge-boom");
                }
            };
            dodgeEx.EffectiveDodgeChanged += val => dSub2.Add(val);
            Assert.Throws<InvalidOperationException>(() => dodgeEx.SetSource(dTok, true));
            Assert.That(dSub2[dSub2.Count - 1], Is.False);
        }

        [Test]
        public void AstraR2_OrderingKnockBackPoiseParryHitboxAndAll6StructSerialization()
        {
            // 1. Cross-epoch wrap-safe ordering
            Assert.That(CombatOrdering.IsNewerReceipt(1u, 42u, 2u, 0u), Is.False);
            Assert.That(CombatOrdering.IsNewerReceipt(1u, 1u, uint.MaxValue, 10u), Is.True);
            Assert.That(CombatOrdering.IsNewerSnapshot(1u, 0u, uint.MaxValue, 99u), Is.True);

            // 2. KnockBack ActorSnapshot sequence/Epoch/LastReceipt + zero-decay underflow preservation
            var cfg = KnockBackConfig.Default2D;
            cfg.DecayMultiplier = 1e-5f;
            var kb = new KnockBackStateMachine(cfg, new CombatActorId(7)) { Epoch = 7u };
            var req = new KnockBackRequest { SourceActor = new CombatActorId(1), Strength = 10f, Direction = CombatVector3.Right, Duration = 0.5f };
            for (int i = 0; i < 13; i++)
                kb.TryApply(req, 0, false, false, true, i * 0.01f);
            Assert.That(kb.ContinuousDecay, Is.EqualTo(0f));

            var predSnap = kb.CapturePredictionSnapshot();
            var actorSnap = new CombatActorSnapshot();
            kb.WriteToActorSnapshot(ref actorSnap);

            var kbFromPred = new KnockBackStateMachine(cfg, new CombatActorId(7));
            kbFromPred.RestorePredictionSnapshot(predSnap);
            var nextPred = kbFromPred.TryApply(req, 0, false, false, true, 1f);
            Assert.That(nextPred.Receipt.Epoch, Is.EqualTo(7u));
            Assert.That(nextPred.Receipt.ReceiptSequence, Is.EqualTo(14u));
            Assert.That(nextPred.Receipt.Duration, Is.EqualTo(0f));

            var kbFromActor = new KnockBackStateMachine(cfg, new CombatActorId(7));
            kbFromActor.RestoreFromActorSnapshot(actorSnap);
            var nextActor = kbFromActor.TryApply(req, 0, false, false, true, 1f);
            Assert.That(nextActor.Receipt.Epoch, Is.EqualTo(7u));
            Assert.That(nextActor.Receipt.ReceiptSequence, Is.EqualTo(14u));
            Assert.That(nextActor.Receipt.Duration, Is.EqualTo(0f));

            // 3. Poise NaN external sink & LastReceipt sanitization + standalone restore not rewinding external sequence
            var poise = new PoiseStateMachine(new CombatActorId(8), 50f);
            var nanSink = new FakeVitalSink { CurrentPoise = float.NaN };
            Assert.That(poise.TryApplyDamage(5f, new CombatActorId(1), nanSink, out _), Is.False);
            var badPoiseSnap = poise.CaptureStandaloneSnapshot();
            badPoiseSnap.LastReceipt = new CombatPoiseReceipt(1u, 1u, new CombatActorId(1), new CombatActorId(8), float.NaN, float.PositiveInfinity, float.NegativeInfinity, false);
            poise.RestoreStandaloneSnapshot(badPoiseSnap);
            Assert.That(poise.LastReceipt.IsValid, Is.False);

            var extSink = new FakeVitalSink { CurrentPoise = 50f, MaxPoise = 50f };
            var snapBeforeExt = poise.CaptureStandaloneSnapshot();
            Assert.That(poise.TryApplyDamage(3f, new CombatActorId(1), extSink, out var extR), Is.True);
            poise.RestoreStandaloneSnapshot(snapBeforeExt);
            Assert.That(poise.TryApplyDamage(2f, new CombatActorId(1), null, out var stdR), Is.True);
            Assert.That(CombatOrdering.IsNewerReceipt(stdR.Epoch, stdR.ReceiptSequence, extR.Epoch, extR.ReceiptSequence), Is.True);

            // 4. Parry snapshot preserves AreaContacts & does not rewind shared generator
            var sharedSeq = new CombatReceiptSequenceGenerator();
            var pipeShared = new DamagePipeline(new CombatActorId(1), sharedSequence: sharedSeq);
            var def = new ParryWindowState(new CombatActorId(1), sharedSeq);
            var atk = new ParryWindowState(new CombatActorId(2));
            def.BeginWindow(CombatParryKind.ParryWeapon, new CombatActorId(1), false);
            atk.BeginWindow(CombatParryKind.MeleeAttack, new CombatActorId(2), false);
            Assert.That(def.TryEvaluateContact(atk, false, true, CombatVector3.Zero, out _), Is.True);
            var afterParrySnap = def.CaptureSnapshot();
            var dmgSink = new FakeVitalSink { CurrentHealth = 100f };
            var dmg1 = pipeShared.Apply(DamageApplicationRequest.CreateDefault(5f), dmgSink);
            def.RestoreSnapshot(afterParrySnap);
            Assert.That(def.TryEvaluateContact(atk, true, true, CombatVector3.Zero, out _), Is.False,
                "Restored post-parry snapshot must retain AreaContacts dedup.");
            var dmg2 = pipeShared.Apply(DamageApplicationRequest.CreateDefault(5f), dmgSink);
            Assert.That(dmg2.Receipt.ReceiptSequence, Is.GreaterThan(dmg1.Receipt.ReceiptSequence));

            // 5. Hitbox reentrant Advance (0.35s / 0.1s, outer 0.2s + inner 0.2s => exactly 3 pulses & closed) + external FeedbackId
            var hb = new HitboxActivationState();
            hb.BeginWindow(0.35f, continuous: true, continuousTickInterval: 0.1f, feedbackId: new CombatFeedbackId(1, 1, true));
            var emitted = new List<CombatFeedbackId>();
            bool triggeredInner = false;
            bool stillActive = hb.Advance(0.2f, out int totalPulses, id =>
            {
                emitted.Add(id);
                if (!triggeredInner)
                {
                    triggeredInner = true;
                    hb.Advance(0.2f, out _);
                }
            });
            Assert.That(stillActive, Is.False);
            Assert.That(hb.IsActive, Is.False);
            Assert.That(totalPulses, Is.EqualTo(3));
            Assert.That(emitted.Count, Is.EqualTo(3));
            Assert.That(emitted[0].PulseId, Is.GreaterThan(1L), "First pulse must not collide with external feedbackId (1,1).");

            // 6. All 6 structs Unity JsonUtility lossless round-trip
            var fb = new CombatFeedbackId(5, 9, true, 2);
            var hitR = new CombatHitReceipt(1u, 2u, new CombatActorId(1), new CombatActorId(2), 50f, 40f, 100f, 60f, 10f, 10f, CombatDamageFlags.Critical, new CombatVector3(1f, 2f, 3f), CombatVector3.Up, fb, -40f, 0f);
            Assert.That(UnityEngine.JsonUtility.FromJson<CombatHitReceipt>(UnityEngine.JsonUtility.ToJson(hitR)), Is.EqualTo(hitR));
            var kbR = new CombatKnockBackReceipt(2u, 2u, new CombatActorId(1), new CombatActorId(2), new CombatVector3(3f, 4f, 5f), 0.4f, 1.5f, true, false, fb);
            Assert.That(UnityEngine.JsonUtility.FromJson<CombatKnockBackReceipt>(UnityEngine.JsonUtility.ToJson(kbR)), Is.EqualTo(kbR));
            var poiseR = new CombatPoiseReceipt(3u, 2u, new CombatActorId(1), new CombatActorId(2), 15f, 30f, 15f, false);
            Assert.That(UnityEngine.JsonUtility.FromJson<CombatPoiseReceipt>(UnityEngine.JsonUtility.ToJson(poiseR)), Is.EqualTo(poiseR));
            var parryR = new CombatParryReceipt(4u, 2u, new CombatActorId(1), new CombatActorId(2), CombatParryKind.ParryWeapon, CombatParryKind.MeleeAttack, 3, new CombatVector3(1f, 0f, 2f));
            Assert.That(UnityEngine.JsonUtility.FromJson<CombatParryReceipt>(UnityEngine.JsonUtility.ToJson(parryR)), Is.EqualTo(parryR));
            var actorRt = UnityEngine.JsonUtility.FromJson<CombatActorSnapshot>(UnityEngine.JsonUtility.ToJson(actorSnap));
            Assert.That(actorRt.KnockBackReceiptSequenceState, Is.EqualTo(actorSnap.KnockBackReceiptSequenceState));
            Assert.That(actorRt.LastKnockBackReceipt, Is.EqualTo(actorSnap.LastKnockBackReceipt));
            var predRt = UnityEngine.JsonUtility.FromJson<KnockBackPredictionSnapshot>(UnityEngine.JsonUtility.ToJson(predSnap));
            Assert.That(predRt.Epoch, Is.EqualTo(predSnap.Epoch));
            Assert.That(predRt.Active, Is.EqualTo(predSnap.Active));
            Assert.That(predRt.Remaining, Is.EqualTo(predSnap.Remaining));
            Assert.That(predRt.StartAt, Is.EqualTo(predSnap.StartAt));
            Assert.That(predRt.OwnsGravity, Is.EqualTo(predSnap.OwnsGravity));
            Assert.That(predRt.ContinuousDecay, Is.EqualTo(predSnap.ContinuousDecay));
            Assert.That(predRt.AirProtectCounter, Is.EqualTo(predSnap.AirProtectCounter));
            Assert.That(predRt.AirborneStallTime, Is.EqualTo(predSnap.AirborneStallTime));
            Assert.That(predRt.ReceiptSequenceState, Is.EqualTo(predSnap.ReceiptSequenceState));
            Assert.That(predRt.LastReceipt, Is.EqualTo(predSnap.LastReceipt));

            // Full ActorSnapshot + PoiseStandaloneSnapshot all-field JsonUtility round-trip
            var fullActor = new CombatActorSnapshot
            {
                Tick = 42u, Epoch = 3u, AuthorityRevision = 9u, ActorId = new CombatActorId(77),
                Health = 88.5f, MaxHealth = 100f, Shield = 12.5f, MaxShield = 50f, Poise = 25f, MaxPoise = 60f,
                SuperArmorLevel = 2, IsDodging = true, IsImmune = true, HasVisibleImmunity = true,
                IsPoiseBroken = false, IsDead = false, IsKnockedBack = true,
                KnockBackRemainingSeconds = 0.25f, KnockBackStartTime = 1.5f, KnockBackOwnsGravity = true,
                KnockBackContinuousDecay = 0.64f, KnockBackAirProtectCounter = 2, KnockBackAirborneStallTime = 0.04f,
                KnockBackReceiptSequenceState = 13u, LastKnockBackReceipt = kbR, InvulnerableUntilTick = 50u
            };
            var fullActorRt = UnityEngine.JsonUtility.FromJson<CombatActorSnapshot>(UnityEngine.JsonUtility.ToJson(fullActor));
            Assert.That(fullActorRt.Tick, Is.EqualTo(fullActor.Tick));
            Assert.That(fullActorRt.Epoch, Is.EqualTo(fullActor.Epoch));
            Assert.That(fullActorRt.AuthorityRevision, Is.EqualTo(fullActor.AuthorityRevision));
            Assert.That(fullActorRt.ActorId, Is.EqualTo(fullActor.ActorId));
            Assert.That(fullActorRt.Health, Is.EqualTo(fullActor.Health));
            Assert.That(fullActorRt.MaxHealth, Is.EqualTo(fullActor.MaxHealth));
            Assert.That(fullActorRt.Shield, Is.EqualTo(fullActor.Shield));
            Assert.That(fullActorRt.MaxShield, Is.EqualTo(fullActor.MaxShield));
            Assert.That(fullActorRt.Poise, Is.EqualTo(fullActor.Poise));
            Assert.That(fullActorRt.MaxPoise, Is.EqualTo(fullActor.MaxPoise));
            Assert.That(fullActorRt.SuperArmorLevel, Is.EqualTo(fullActor.SuperArmorLevel));
            Assert.That(fullActorRt.IsDodging, Is.EqualTo(fullActor.IsDodging));
            Assert.That(fullActorRt.IsImmune, Is.EqualTo(fullActor.IsImmune));
            Assert.That(fullActorRt.HasVisibleImmunity, Is.EqualTo(fullActor.HasVisibleImmunity));
            Assert.That(fullActorRt.IsPoiseBroken, Is.EqualTo(fullActor.IsPoiseBroken));
            Assert.That(fullActorRt.IsDead, Is.EqualTo(fullActor.IsDead));
            Assert.That(fullActorRt.IsKnockedBack, Is.EqualTo(fullActor.IsKnockedBack));
            Assert.That(fullActorRt.KnockBackRemainingSeconds, Is.EqualTo(fullActor.KnockBackRemainingSeconds));
            Assert.That(fullActorRt.KnockBackStartTime, Is.EqualTo(fullActor.KnockBackStartTime));
            Assert.That(fullActorRt.KnockBackOwnsGravity, Is.EqualTo(fullActor.KnockBackOwnsGravity));
            Assert.That(fullActorRt.KnockBackContinuousDecay, Is.EqualTo(fullActor.KnockBackContinuousDecay));
            Assert.That(fullActorRt.KnockBackAirProtectCounter, Is.EqualTo(fullActor.KnockBackAirProtectCounter));
            Assert.That(fullActorRt.KnockBackAirborneStallTime, Is.EqualTo(fullActor.KnockBackAirborneStallTime));
            Assert.That(fullActorRt.KnockBackReceiptSequenceState, Is.EqualTo(fullActor.KnockBackReceiptSequenceState));
            Assert.That(fullActorRt.LastKnockBackReceipt, Is.EqualTo(fullActor.LastKnockBackReceipt));
            Assert.That(fullActorRt.InvulnerableUntilTick, Is.EqualTo(fullActor.InvulnerableUntilTick));

            var poiseFullSnap = new PoiseStandaloneSnapshot
            {
                Epoch = 4u, CurrentPoise = 18.5f, MaxPoise = 50f, IsBroken = true,
                ReceiptSequenceState = 11u, ExternalMutationVersion = 2, LastReceipt = poiseR
            };
            var poiseRt = UnityEngine.JsonUtility.FromJson<PoiseStandaloneSnapshot>(UnityEngine.JsonUtility.ToJson(poiseFullSnap));
            Assert.That(poiseRt.Epoch, Is.EqualTo(poiseFullSnap.Epoch));
            Assert.That(poiseRt.CurrentPoise, Is.EqualTo(poiseFullSnap.CurrentPoise));
            Assert.That(poiseRt.MaxPoise, Is.EqualTo(poiseFullSnap.MaxPoise));
            Assert.That(poiseRt.IsBroken, Is.EqualTo(poiseFullSnap.IsBroken));
            Assert.That(poiseRt.ReceiptSequenceState, Is.EqualTo(poiseFullSnap.ReceiptSequenceState));
            Assert.That(poiseRt.ExternalMutationVersion, Is.EqualTo(poiseFullSnap.ExternalMutationVersion));
            Assert.That(poiseRt.LastReceipt, Is.EqualTo(poiseFullSnap.LastReceipt));
        }

        [Test]
        public void AstraR3_ExactFloatToDecimalShieldRefillSuperArmorCyclesEpochWrapAndFeedbackWrap()
        {
            // 1. Exact float->decimal: 2^25 - 2 and 2^54 - 2^30 preserve exact AppliedDamage without 7-digit rounding
            var s25 = new FakeVitalSink { CurrentHealth = 33554432f, MaxHealth = 33554432f };
            var p = new DamagePipeline(new CombatActorId(1));
            var r25 = p.Apply(DamageApplicationRequest.CreateDefault(2f), s25);
            Assert.That(r25.Receipt.AppliedDamage, Is.EqualTo(2f).Within(1e-4f));

            var s54 = new FakeVitalSink { CurrentHealth = 18014398509481984f, MaxHealth = 18014398509481984f };
            var r54 = p.Apply(DamageApplicationRequest.CreateDefault(1073741824f), s54);
            Assert.That(r54.Receipt.AppliedDamage, Is.EqualTo(1073741824f).Within(1f));
            Assert.That(r54.Receipt.HealthAfter, Is.LessThan(r54.Receipt.HealthBefore));

            // 2. Initial 0 shield -> inner beforeApply refills +10 -> outer breaks -10 => ShieldBroken == true
            var s0 = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f, CurrentShield = 0f, MaxShield = 10f };
            var r0 = p.Apply(DamageApplicationRequest.CreateDefault(10f), s0, customApply: (d, _, _) =>
            {
                p.Apply(DamageApplicationRequest.CreateDefault(0f), s0, beforeApply: (_, _) => s0.CurrentShield = 10f);
                s0.ApplyDamage(d, false);
            });
            Assert.That((r0.Receipt.Flags & CombatDamageFlags.ShieldBroken) != 0, Is.True);

            // 3. Inner HitResolved refills shield -> outer breaks shield again => AppliedDamage == 10 and ShieldBroken == true
            var sHr = new FakeVitalSink { CurrentHealth = 100f, MaxHealth = 100f, CurrentShield = 10f, MaxShield = 10f };
            var pHr = new DamagePipeline(new CombatActorId(2));
            bool refilledInEvent = false;
            pHr.HitResolved += _ =>
            {
                if (!refilledInEvent)
                {
                    refilledInEvent = true;
                    sHr.CurrentShield = 10f;
                }
            };
            var rHr = pHr.Apply(DamageApplicationRequest.CreateDefault(10f), sHr, customApply: (d, _, _) =>
            {
                pHr.Apply(DamageApplicationRequest.CreateDefault(10f), sHr);
                sHr.ApplyDamage(d, false);
            });
            Assert.That(rHr.Receipt.AppliedDamage, Is.EqualTo(10f).Within(1e-4f));
            Assert.That((rHr.Receipt.Flags & CombatDamageFlags.ShieldBroken) != 0, Is.True);

            // 4. SuperArmor: re-attach B then advance cycle again => exactly 1 invalidation; promote B to permanent => 0 invalidations & survives
            var sa1 = new SuperArmorLedger<CombatArmorLevel>(CombatArmorLevel.None);
            var a1 = new object();
            var b1 = new object();
            sa1.SetSource(a1, CombatArmorLevel.Tier1);
            int b1Invalidations = 0;
            bool step1Done = false;
            sa1.EffectiveLevelChanged += lvl =>
            {
                if (!step1Done && lvl == CombatArmorLevel.Tier3)
                {
                    step1Done = true;
                    sa1.SetAttachedToCurrentCycle(a1, CombatArmorLevel.Tier1);
                    sa1.SetAttachedToCurrentCycle(b1, CombatArmorLevel.Tier2);
                    sa1.SetBaseline(CombatArmorLevel.Tier1);
                }
            };
            sa1.AttachedSourceInvalidated += tok => { if (ReferenceEquals(tok, b1)) b1Invalidations++; };
            sa1.SetAttachedToCurrentCycle(b1, CombatArmorLevel.Tier3);
            Assert.That(b1Invalidations, Is.EqualTo(1));

            var sa2 = new SuperArmorLedger<CombatArmorLevel>(CombatArmorLevel.None);
            var a2 = new object();
            var b2 = new object();
            sa2.SetSource(a2, CombatArmorLevel.Tier1);
            bool promoted = false;
            sa2.EffectiveLevelChanged += lvl =>
            {
                if (!promoted && lvl == CombatArmorLevel.Tier3)
                {
                    promoted = true;
                    sa2.SetAttachedToCurrentCycle(a2, CombatArmorLevel.Tier1);
                    sa2.SetSource(b2, CombatArmorLevel.Tier2);
                }
            };
            sa2.AttachedSourceInvalidated += tok => { if (ReferenceEquals(tok, b2)) sa2.ClearSource(b2); };
            sa2.SetAttachedToCurrentCycle(b2, CombatArmorLevel.Tier3);
            Assert.That(sa2.EffectiveLevel, Is.EqualTo(CombatArmorLevel.Tier2));

            // 5. KnockBack reusing CombatActorSnapshot across Epoch updates Epoch cleanly
            var kbReuse = new KnockBackStateMachine(KnockBackConfig.Default2D, new CombatActorId(3)) { Epoch = 7u };
            var reusableSnap = new CombatActorSnapshot { Epoch = 7u };
            kbReuse.Epoch = 8u;
            var kbReq = new KnockBackRequest { SourceActor = new CombatActorId(1), Strength = 10f, Direction = CombatVector3.Right, Duration = 0.3f };
            kbReuse.TryApply(kbReq, 0, false, false, true, 0f);
            kbReuse.WriteToActorSnapshot(ref reusableSnap);
            Assert.That(reusableSnap.Epoch, Is.EqualTo(8u));
            var kbClone = new KnockBackStateMachine(KnockBackConfig.Default2D, new CombatActorId(3));
            kbClone.RestoreFromActorSnapshot(reusableSnap);
            var kbNext = kbClone.TryApply(kbReq, 0, false, false, true, 0.1f);
            Assert.That(kbNext.Receipt.Epoch, Is.EqualTo(8u));

            // 6. Poise cross-epoch external sink (including synchronous reentrant RestoreStandaloneSnapshot inside DecreasePoise) never rewinds
            var poise = new PoiseStateMachine(new CombatActorId(4), 50f) { Epoch = 1u };
            var oldPoiseSnap = poise.CaptureStandaloneSnapshot();
            poise.Epoch = 2u;
            var reentrantSink = new ReentrantPoiseSink(50f, () => poise.RestoreStandaloneSnapshot(oldPoiseSnap, restoreReceiptSequence: true));
            Assert.That(poise.TryApplyDamage(5f, new CombatActorId(1), reentrantSink, out var extR2), Is.True);
            poise.RestoreStandaloneSnapshot(oldPoiseSnap, restoreReceiptSequence: true);
            Assert.That(poise.TryApplyDamage(5f, new CombatActorId(1), null, out var stdR2), Is.True);
            Assert.That(extR2.Epoch, Is.EqualTo(2u));
            Assert.That(stdR2.Epoch, Is.EqualTo(2u));
            Assert.That(CombatOrdering.IsNewerReceipt(stdR2.Epoch, stdR2.ReceiptSequence, extR2.Epoch, extR2.ReceiptSequence), Is.True);

            // 7. CombatFeedbackIdGenerator wraparound collision avoidance: (7, long.MaxValue) then (1, 1) -> pulse is (1, 2)
            var gen = new CombatFeedbackIdGenerator();
            var hb = new HitboxActivationState(gen);
            hb.BeginWindow(1f, true, 0.1f, new CombatFeedbackId(7, long.MaxValue, true));
            hb.EndWindow();
            hb.BeginWindow(1f, true, 0.1f, new CombatFeedbackId(1, 1, true));
            hb.Advance(0.1f, out int pCount);
            Assert.That(pCount, Is.EqualTo(1));
            Assert.That(hb.CurrentFeedbackId.PulseId, Is.Not.EqualTo(1L));
            Assert.That(hb.CurrentFeedbackId.IsValid, Is.True);
        }

        [Test]
        public void HitboxActivationState_SuspensionIsOrthogonalToWindowLifecycleAndPausesAdvance()
        {
            var hb = new HitboxActivationState();
            var target = new CombatActorId(42);
            var ownerA = new object();
            var ownerB = new object();

            // 1. Active window suspends and resumes cleanly while pausing Advance
            hb.BeginWindow(windowDuration: 1f, continuous: true, continuousTickInterval: 0.25f);
            Assert.That(hb.IsEffectivelyActive, Is.True);

            hb.SetSuspended(true);
            Assert.That(hb.IsActive, Is.True);
            Assert.That(hb.IsSuspended, Is.True);
            Assert.That(hb.IsEffectivelyActive, Is.False);
            Assert.That(hb.TryAdmitTarget(target), Is.False, "Suspended hitbox must reject target admission.");
            Assert.That(hb.TryAdmitTargetAtTime(target, 0.5f), Is.False);
            Assert.That(hb.Advance(0.5f, out int suspendedPulses), Is.True);
            Assert.That(suspendedPulses, Is.EqualTo(0));
            Assert.That(hb.ElapsedSeconds, Is.EqualTo(0f).Within(1e-5f));

            hb.SetSuspended(false);
            Assert.That(hb.IsEffectivelyActive, Is.True);
            Assert.That(hb.TryAdmitTarget(target), Is.True);

            // 2. EndWindow while suspended must NOT resurrect on resume (freeze + interrupt safety)
            hb.SetSuspended(true);
            hb.EndWindow();
            Assert.That(hb.IsActive, Is.False);
            Assert.That(hb.IsSuspended, Is.True);
            Assert.That(hb.IsEffectivelyActive, Is.False);

            hb.SetSuspended(false);
            Assert.That(hb.IsActive, Is.False);
            Assert.That(hb.IsEffectivelyActive, Is.False);
            Assert.That(hb.TryAdmitTarget(new CombatActorId(43)), Is.False);

            // 3. BeginWindow while suspended stays suppressed until all owners resume
            Assert.That(hb.Suspend(ownerA), Is.True);
            Assert.That(hb.Suspend(ownerB), Is.True);
            hb.BeginWindow(windowDuration: 1f);
            Assert.That(hb.IsActive, Is.True);
            Assert.That(hb.IsEffectivelyActive, Is.False);
            Assert.That(hb.Resume(ownerA), Is.True);
            Assert.That(hb.IsEffectivelyActive, Is.False, "Remaining suspend owner must keep hitbox suppressed.");
            Assert.That(hb.Resume(ownerB), Is.True);
            Assert.That(hb.IsEffectivelyActive, Is.True);

            // 4. ClearSuspensions resets both default and owned suspensions; owner API is idempotent per owner
            Assert.That(hb.Suspend(ownerA), Is.True);
            Assert.That(hb.Suspend(ownerA), Is.False, "Same owner suspend is idempotent (set semantics, not ref-counted).");
            Assert.That(hb.Resume(ownerA), Is.True);
            Assert.That(hb.IsSuspended, Is.False);
            hb.SetSuspended(true);
            hb.Suspend(ownerA);
            hb.ClearSuspensions();
            Assert.That(hb.IsSuspended, Is.False);
            Assert.That(hb.IsEffectivelyActive, Is.True);

            // 5. Suspending inside the final expiring pulse must still complete window expiry
            var expHb = new HitboxActivationState();
            expHb.BeginWindow(windowDuration: 0.25f, continuous: true, continuousTickInterval: 0.25f);
            Assert.That(expHb.Advance(0.25f, out int expPulses, _ => expHb.SetSuspended(true)), Is.False);
            Assert.That(expPulses, Is.EqualTo(1));
            Assert.That(expHb.IsActive, Is.False, "Expired window must end even if final pulse callback suspended it.");
            expHb.SetSuspended(false);
            Assert.That(expHb.IsEffectivelyActive, Is.False);
            Assert.That(expHb.TryAdmitTarget(new CombatActorId(99)), Is.False);
        }

        [Test]
        public void DamagePipeline_SteadyStateMultiSubscriberApply_AllocatesZeroBytesAndPreservesExceptionIsolation()
        {
            var sinkA = new FakeVitalSink { CurrentHealth = 100000f, MaxHealth = 100000f };
            var sinkB = new FakeVitalSink { CurrentHealth = 100000f, MaxHealth = 100000f };
            var pipeline = new DamagePipeline(new CombatActorId(7));
            int countA = 0, countB = 0;
            Action<CombatHitReceipt> handlerA = _ => countA++;
            Action<CombatHitReceipt> handlerB = _ => countB++;
            pipeline.HitResolved += handlerA;
            pipeline.HitResolved += handlerB;

            var req = DamageApplicationRequest.CreateDefault(10f, new CombatActorId(1));
            req.CanReceiveDamage = true;
            // Warm up dictionary/stackPool/frameNodePool/invocation cache across both sinks
            pipeline.Apply(in req, sinkA);
            pipeline.Apply(in req, sinkB);
            Assert.That(countA, Is.EqualTo(2));
            Assert.That(countB, Is.EqualTo(2));

            // Verify steady-state zero internal pool/snapshot allocations AND strict 0 B GC allocation via Unity's native GC constraint.
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            int ReadCounter(string propName) => (int)typeof(DamagePipeline).GetProperty(propName, Priv).GetValue(pipeline);

            int stacksBefore = ReadCounter("SinkStackAllocationsForTest");
            int nodesBefore = ReadCounter("FrameNodeAllocationsForTest");
            int snapsBefore = ReadCounter("HitResolvedSnapshotBuildsForTest");

            Assert.That(() =>
            {
                var probe = new byte[128];
                GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(),
                "Unity GC allocation constraint must actively detect known managed allocations.");

            Assert.That(() =>
            {
                for (int i = 0; i < 64; i++)
                    pipeline.Apply(in req, (i & 1) == 0 ? sinkA : sinkB);
            }, AllocIs.Not.AllocatingGCMemory(),
                "Steady-state DamagePipeline.Apply across pooled stacks/nodes/cached HitResolved must allocate 0 managed bytes.");

            Assert.That(ReadCounter("SinkStackAllocationsForTest"), Is.EqualTo(stacksBefore),
                "Steady-state DamagePipeline.Apply must reuse pooled Stack<FrameNode> instances across alternating sinks.");
            Assert.That(ReadCounter("FrameNodeAllocationsForTest"), Is.EqualTo(nodesBefore),
                "Steady-state DamagePipeline.Apply must reuse pooled FrameNode instances.");
            Assert.That(ReadCounter("HitResolvedSnapshotBuildsForTest"), Is.EqualTo(snapsBefore),
                "Steady-state DamagePipeline.Apply must reuse cached HitResolved invocation list.");
            Assert.That(countA, Is.EqualTo(66));
            Assert.That(countB, Is.EqualTo(66));

            // Verify standalone remove immediately invalidates cache (without a subsequent add!)
            pipeline.HitResolved -= handlerB;
            pipeline.Apply(in req, sinkA);
            Assert.That(countA, Is.EqualTo(67));
            Assert.That(countB, Is.EqualTo(66), "Unsubscribed handlerB must not fire after standalone remove.");
            Assert.That(ReadCounter("HitResolvedSnapshotBuildsForTest"), Is.EqualTo(snapsBefore + 1));

            // Verify exception isolation after re-subscribing
            pipeline.HitResolved += _ => throw new InvalidOperationException("boom");
            pipeline.HitResolved += handlerB;
            Assert.Throws<InvalidOperationException>(() => pipeline.Apply(in req, sinkA));
            Assert.That(countA, Is.EqualTo(68));
            Assert.That(countB, Is.EqualTo(67));
        }
    }
}
