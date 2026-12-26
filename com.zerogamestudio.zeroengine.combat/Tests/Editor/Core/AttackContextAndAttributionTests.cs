using NUnit.Framework;
#if UNITY_5_3_OR_NEWER
using UnityEngine.TestTools.Constraints;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
#endif
using ZeroEngine.Combat.Core;

namespace ZeroEngine.Combat.Tests.Core
{
    public class AttackContextAndAttributionTests
    {
        private sealed class MockSink : IDamageVitalSink
        {
            public float CurrentHealth { get; set; } = 100f;
            public float MaxHealth { get; set; } = 100f;
            public float CurrentShield { get; set; }
            public float MaxShield { get; set; }
            public bool IsDying => CurrentHealth <= 0f;

            public void ApplyHeal(float amount) => CurrentHealth = System.Math.Min(MaxHealth, CurrentHealth + amount);
            public void ApplyDamage(float amount, bool bypassShield) => CurrentHealth = System.Math.Max(0f, CurrentHealth - amount);
        }

        [Test]
        public void ActorLifetime_PreventsPoolReuseMisattribution()
        {
            var gen1 = new CombatActorLifetime(new CombatActorId(42ul), 1u);
            var gen2 = new CombatActorLifetime(new CombatActorId(42ul), 2u);

            Assert.IsTrue(gen1.Matches(new CombatActorId(42ul), 1u));
            Assert.IsFalse(gen1.Matches(new CombatActorId(42ul), 2u));
            Assert.IsFalse(gen1.Matches(gen2));
        }

        [Test]
        public void AttackAttribution_PartAndReflectRules()
        {
            var boss = new CombatActorLifetime(new CombatActorId(100ul), 1u);
            var turret = new CombatActorLifetime(new CombatActorId(101ul), 1u);
            var player = new CombatActorLifetime(new CombatActorId(200ul), 1u);

            var partAttr = AttackAttribution.CreateForPart(turret, boss, teamId: 2);
            Assert.AreEqual(turret, partAttr.SourceActor);
            Assert.AreEqual(boss, partAttr.EffectiveCreditActor);
            Assert.IsFalse(partAttr.CanHit(boss, targetTeamId: 2));
            Assert.IsFalse(partAttr.CanHit(turret, targetTeamId: 2));
            Assert.IsTrue(partAttr.CanHit(player, targetTeamId: 1));

            // After player reflects turret's projectile, reflected shot MUST be able to hit original turret and boss.
            var reflected = partAttr.CreateReflected(player, newTeamId: 1);
            Assert.IsTrue(reflected.IsReflected);
            Assert.AreEqual(turret, reflected.OriginalActor);
            Assert.IsFalse(reflected.CanHit(player, targetTeamId: 1));
            Assert.IsTrue(reflected.CanHit(turret, targetTeamId: 2, targetOwner: boss));
            Assert.IsTrue(reflected.CanHit(boss, targetTeamId: 2));

            // Block/thorns reflect damage carries NoReflect to prevent recursion.
            var thorns = AttackAttribution.CreateReflectDamage(player, defenderTeamId: 1);
            Assert.IsTrue(thorns.NoReflect);
        }

        [Test]
        public void AttackGeometry_OppositeSideSwordVsBoss_ResolvesBlockAndKnockbackFromSword()
        {
            // Boss is at x = -10 (left of player), Player at x = 0 facing RIGHT (+1), Sword at x = +4 (in front of player).
            var bossPos = new CombatVector3(-10f, 0f, 0f);
            var playerPos = new CombatVector3(0f, 0f, 0f);
            var swordPos = new CombatVector3(4f, 0f, 0f);

            var geo = AttackGeometry.Create(CombatSpaceMode.Planar2D, attackOrigin: swordPos);

            // Facing right (+1) toward sword at +4 -> angle ~ 0 deg (FRONT, blockable!)
            float blockAngle = geo.ResolveBlockAngleDegrees2D(playerPos, facingDirection: 1, fallbackOrigin: bossPos);
            Assert.That(blockAngle, Is.EqualTo(0f).Within(0.01f));

            // Knockback from sword on right pushes player LEFT (-1), NOT right from boss on left!
            int kbDir = geo.ResolveHorizontalKnockbackSign(playerPos, fallbackOrigin: bossPos);
            Assert.AreEqual(-1, kbDir);
        }

        [Test]
        public void AttackGeometry_ZeroOriginIsValidPosition()
        {
            var geo = AttackGeometry.Create(CombatSpaceMode.Planar2D, attackOrigin: CombatVector3.Zero);
            Assert.IsTrue(geo.HasAttackOrigin);
            var approach = geo.ResolveApproachDirection(new CombatVector3(5f, 0f, 0f), fallbackOrigin: new CombatVector3(99f, 0f, 0f));
            Assert.That(approach.X, Is.EqualTo(1f).Within(1e-4f));
        }

        [Test]
        public void DamagePipeline_Bridges310AttributionAndGeometryCompatibly()
        {
            var pipeline = new DamagePipeline(new CombatActorId(200ul));
            var sink = new MockSink();
            var attacker = new CombatActorLifetime(new CombatActorId(100ul), 3u);

            var req = DamageApplicationRequest.CreateDefault(25f, new CombatActorId(999ul));
            req.Attribution = AttackAttribution.CreateReflectDamage(attacker, defenderTeamId: 1);
            req.Geometry = AttackGeometry.Create(
                CombatSpaceMode.Planar2D,
                attackOrigin: new CombatVector3(2f, 1f, 0f),
                hitPoint: new CombatVector3(1f, 1f, 0f),
                hitNormal: new CombatVector3(-1f, 0f, 0f));
            req.Identity = new AttackIdentity(attackId: 77L, windowVersion: 2, emitterId: 33ul, castId: 5u, axisId: 1, generation: 3u);

            var result = pipeline.Apply(req, sink);
            Assert.IsTrue(result.Processed);
            // 3.1 Attribution.SourceActor MUST take precedence over stale legacy SourceActor!
            Assert.AreEqual(attacker.ActorId, result.Receipt.SourceActor);
            Assert.AreEqual(attacker, result.Receipt.Attribution.SourceActor);
            Assert.AreEqual(req.Identity, result.Receipt.Identity);
            Assert.AreEqual(req.Geometry, result.Receipt.Geometry);
            Assert.IsTrue((result.Receipt.Flags & CombatDamageFlags.NoReflect) != 0);
            Assert.AreEqual(new CombatVector3(1f, 1f, 0f), result.Receipt.HitPoint);
            Assert.AreEqual(75f, sink.CurrentHealth, 1e-4f);

            // Legacy-only SourceActor with NoReflect preserves unknown Generation=0 and synchronizes NoReflect (#18).
            var legacyReq = DamageApplicationRequest.CreateDefault(10f, new CombatActorId(888ul));
            legacyReq.Attribution.NoReflect = true;
            var legacyRes = pipeline.Apply(legacyReq, sink);
            Assert.IsTrue(legacyRes.Processed);
            Assert.AreEqual(0u, legacyRes.Receipt.Attribution.SourceActor.Generation, "Legacy SourceActor must not forge Generation=1.");
            Assert.IsTrue(legacyRes.Receipt.Attribution.NoReflect);
            Assert.IsTrue((legacyRes.Receipt.Flags & CombatDamageFlags.NoReflect) != 0);

            // Recycled ActorId with a strictly different generation is NOT filtered as self-hit (#19).
            var oldGen = new CombatActorLifetime(new CombatActorId(100ul), 1u);
            var newGen = new CombatActorLifetime(new CombatActorId(100ul), 2u);
            var attr = AttackAttribution.Create(oldGen, teamId: 2);
            Assert.IsFalse(attr.CanHit(oldGen, targetTeamId: 1));
            Assert.IsTrue(attr.CanHit(newGen, targetTeamId: 1), "Recycled entity with new generation must not be blocked as self-hit.");

            // Legacy 16-param CombatHitReceipt constructor remains binary-compatible (#22).
            var legacyCtorReceipt = new CombatHitReceipt(
                1u, 1u, new CombatActorId(1ul), new CombatActorId(2ul),
                10f, 10f, 100f, 90f, 0f, 0f,
                CombatDamageFlags.None, CombatVector3.Zero, CombatVector3.Up, default, -10f, 0f);
            Assert.IsTrue(legacyCtorReceipt.IsValid);

            // Block-bounded standalone CombatFeedbackIdGenerator refills a new disjoint block at block limit (#8).
            var genA = new CombatFeedbackIdGenerator();
            var genB = new CombatFeedbackIdGenerator();
            genA.ResetToUniqueBlock();
            genB.ResetToUniqueBlock();
            var bFirst = genB.CreateAttack();
            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            long limitA = (long)typeof(CombatFeedbackIdGenerator).GetField("attackBlockLimit", Priv).GetValue(genA);
            typeof(CombatFeedbackIdGenerator).GetField("nextAttackId", Priv).SetValue(genA, limitA);
            var aRefilled = genA.CreateAttack();
            Assert.AreNotEqual(bFirst.AttackId, aRefilled.AttackId, "Exhausted block must refill a fresh disjoint block instead of overflowing into adjacent block.");
            Assert.Greater(aRefilled.AttackId, bFirst.AttackId);
        }

        [Test]
        public void DamagePipeline_SteadyStateApply_AllocatesZeroManagedBytesAndReusesPools()
        {
            var sinkA = new MockSink();
            var sinkB = new MockSink();
            var pipeline = new DamagePipeline(new CombatActorId(42ul));
            int countA = 0, countB = 0;
            System.Action<CombatHitReceipt> handlerA = _ => countA++;
            System.Action<CombatHitReceipt> handlerB = _ => countB++;
            pipeline.HitResolved += handlerA;
            pipeline.HitResolved += handlerB;

            var req = DamageApplicationRequest.CreateDefault(0.01f, new CombatActorId(1ul));
            req.CanReceiveDamage = true;

            // Warm up dictionary/stackPool/frameNodePool/cachedHitResolvedList across both sinks
            pipeline.Apply(in req, sinkA);
            pipeline.Apply(in req, sinkB);

            const System.Reflection.BindingFlags Priv = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            int ReadCounter(string propName) => (int)typeof(DamagePipeline).GetProperty(propName, Priv).GetValue(pipeline);

            int stacksBefore = ReadCounter("SinkStackAllocationsForTest");
            int nodesBefore = ReadCounter("FrameNodeAllocationsForTest");
            int snapsBefore = ReadCounter("HitResolvedSnapshotBuildsForTest");

#if UNITY_5_3_OR_NEWER
            Assert.That(() =>
            {
                var probe = new byte[128];
                System.GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(),
                "Unity GC allocation constraint must actively detect known managed allocations.");

            Assert.That(() =>
            {
                for (int i = 0; i < 64; i++)
                    pipeline.Apply(in req, (i & 1) == 0 ? sinkA : sinkB);
            }, AllocIs.Not.AllocatingGCMemory(),
                "Steady-state DamagePipeline.Apply must allocate 0 managed bytes.");
#else
            long probeBefore = System.GC.GetAllocatedBytesForCurrentThread();
            var probeObj = new byte[128];
            System.GC.KeepAlive(probeObj);
            long probeDelta = System.GC.GetAllocatedBytesForCurrentThread() - probeBefore;
            Assert.Greater(probeDelta, 0L, ".NET runtime must actively measure per-thread managed allocations.");

            long allocBefore = System.GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 64; i++)
                pipeline.Apply(in req, (i & 1) == 0 ? sinkA : sinkB);
            long allocDelta = System.GC.GetAllocatedBytesForCurrentThread() - allocBefore;
            Assert.AreEqual(0L, allocDelta, "Steady-state DamagePipeline.Apply must allocate 0 managed bytes.");
#endif

            Assert.AreEqual(stacksBefore, ReadCounter("SinkStackAllocationsForTest"));
            Assert.AreEqual(nodesBefore, ReadCounter("FrameNodeAllocationsForTest"));
            Assert.AreEqual(snapsBefore, ReadCounter("HitResolvedSnapshotBuildsForTest"));
            Assert.AreEqual(66, countA);
            Assert.AreEqual(66, countB);
        }
    }
}
