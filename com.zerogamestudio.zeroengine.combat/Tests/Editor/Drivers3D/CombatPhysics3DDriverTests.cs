using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Physics3D;

namespace ZeroEngine.Combat.Tests.Physics3D
{
    public sealed class CombatPhysics3DDriverTests
    {
        private readonly List<Object> owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = owned.Count - 1; i >= 0; i--)
                if (owned[i]) Object.DestroyImmediate(owned[i]);
            owned.Clear();
        }

        private sealed class SimpleSink : IDamageVitalSink
        {
            public float CurrentHealth { get; set; } = 100f;
            public float MaxHealth => 100f;
            public float CurrentShield { get; set; }
            public float MaxShield => 0f;
            public bool IsDying => false;
            public void ApplyHeal(float amount) => CurrentHealth = Mathf.Min(MaxHealth, CurrentHealth + amount);
            public void ApplyDamage(float amount, bool bypassShield) => CurrentHealth = Mathf.Max(0f, CurrentHealth - amount);
        }

        [Test]
        public void HurtboxParryAndHitbox3D_SyncCollidersFilterAreaAndBuildAnticipation()
        {
            var go = new GameObject("Hurtbox3DTarget");
            owned.Add(go);
            var hurtbox = go.AddComponent<HurtboxDriver3D>();
            hurtbox.ConfigureBoxBounds(Vector3.zero, new Vector3(2f, 2f, 2f), isTrigger: true);
            Assert.That(hurtbox.HurtboxCollider, Is.Not.Null);
            Assert.That(hurtbox.HurtboxCollider.enabled, Is.True);

            var tok = new object();
            hurtbox.Pipeline.Dodge.SetSource(tok, true);
            Assert.That(hurtbox.HurtboxCollider.enabled, Is.False);
            hurtbox.Pipeline.Dodge.ClearSource(tok);
            Assert.That(hurtbox.HurtboxCollider.enabled, Is.True);

            var sink = new SimpleSink();
            var res = hurtbox.ApplyHit(DamageApplicationRequest.CreateDefault(40f, new CombatActorId(1)), sink);
            Assert.That(res.Processed, Is.True);
            Assert.That(sink.CurrentHealth, Is.EqualTo(60f).Within(0.001f));

            // ParryDriver3D area filter & version dedup
            var defGo = new GameObject("ParryDef3D");
            var atkGo = new GameObject("ParryAtk3D");
            owned.Add(defGo);
            owned.Add(atkGo);
            var defParry = defGo.AddComponent<ParryDriver3D>();
            var atkParry = atkGo.AddComponent<ParryDriver3D>();
            defParry.BeginBoxWindow(Vector3.zero, Vector3.one, CombatParryKind.ParryWeapon, new CombatActorId(1), false);
            atkParry.BeginBoxWindow(Vector3.zero, Vector3.one, CombatParryKind.MeleeAttack, new CombatActorId(2), false);
            defParry.SetAreaFilter(_ => false);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.False);
            defParry.SetAreaFilter(_ => true);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.True);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: true), Is.False);
            atkParry.SetColliderEnabled(false);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.False);

            // Inactive GameObject hosting parryCollider must be rejected even if collider.enabled is true
            atkParry.SetColliderEnabled(true);
            atkGo.SetActive(false);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.False);
            atkGo.SetActive(true);

            // HitboxDriver3D query & anticipation volume
            var hitGo = new GameObject("Hitbox3D");
            owned.Add(hitGo);
            var hitbox = hitGo.AddComponent<HitboxDriver3D>();
            Assert.That(hitbox.QueryBox(Vector3.zero, new Vector3(2f, 2f, 2f), Quaternion.identity, null), Is.EqualTo(0),
                "Inactive hitbox must not query Physics3D.");
            hitbox.State.BeginWindow(1f);
            Physics.SyncTransforms();
            var found = new List<Collider>();
            int hitCount = hitbox.QueryBox(Vector3.zero, new Vector3(2f, 2f, 2f), Quaternion.identity, found.Add);
            Assert.That(hitCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(found, Contains.Item(hurtbox.HurtboxCollider));

            var vol = hitbox.BuildBoxAnticipation(new Vector3(1f, 2f, 3f), new Vector3(2f, 2f, 4f), Quaternion.identity, 0.25f);
            Assert.That(vol.IsValid, Is.True);
            Assert.That(vol.SpaceMode, Is.EqualTo(CombatSpaceMode.Spatial3D));
            Assert.That(vol.Size.Z, Is.EqualTo(4f).Within(0.001f));
        }

        [Test]
        public void HurtboxDriver3D_SharedPipeline_DisablingSubZoneDoesNotClearSharedDodgeOrImmunity()
        {
            var shared = new DamagePipeline(new CombatActorId(100));
            var bodyGo = new GameObject("Body3D");
            var headGo = new GameObject("Head3D");
            owned.Add(bodyGo);
            owned.Add(headGo);

            var body = bodyGo.AddComponent<HurtboxDriver3D>();
            var head = headGo.AddComponent<HurtboxDriver3D>();
            body.ConfigureBoxBounds(Vector3.zero, Vector3.one);
            head.ConfigureBoxBounds(Vector3.zero, Vector3.one);
            body.BindPipeline(shared, takeOwnership: false);
            head.BindPipeline(shared, takeOwnership: false);

            var dodgeTok = new object();
            var immuneTok = new object();
            shared.Dodge.SetSource(dodgeTok, true);
            shared.Immunity.SetSource(immuneTok, showVisual: true);
            Assert.That(body.HurtboxCollider.enabled, Is.False);
            Assert.That(head.HurtboxCollider.enabled, Is.False);

            headGo.SetActive(false);
            Assert.That(shared.Dodge.EffectiveDodge, Is.True, "Disabling non-owning sub-hurtbox must preserve shared dodge.");
            Assert.That(shared.Immunity.IsImmune, Is.True, "Disabling non-owning sub-hurtbox must preserve shared immunity.");
            Assert.That(body.HurtboxCollider.enabled, Is.False);
            Assert.That(head.HurtboxCollider.enabled, Is.False);

            int headHitEvents = 0;
            head.OnHitResolved += _ => headHitEvents++;
            shared.Dodge.ClearSource(dodgeTok);
            shared.Immunity.ClearSource(immuneTok);
            Assert.That(body.HurtboxCollider.enabled, Is.True);
            Assert.That(head.HurtboxCollider.enabled, Is.False);
            body.ApplyHit(DamageApplicationRequest.CreateDefault(10f, new CombatActorId(1)), new SimpleSink());
            Assert.That(headHitEvents, Is.EqualTo(0));

            headGo.SetActive(true);
            head.SyncColliderState();
            Assert.That(head.HurtboxCollider.enabled, Is.True);
        }

        [Test]
        public void HitboxDriver3D_ReentrantQuery_CompletesWithoutBufferCorruption()
        {
            var t1 = new GameObject("T3D_1");
            var t2 = new GameObject("T3D_2");
            var hitGo = new GameObject("Hitbox3D_Reentrant");
            owned.Add(t1);
            owned.Add(t2);
            owned.Add(hitGo);

            t1.AddComponent<BoxCollider>().size = new Vector3(2f, 2f, 2f);
            t2.AddComponent<BoxCollider>().size = new Vector3(2f, 2f, 2f);
            Physics.SyncTransforms();

            var hitbox = hitGo.AddComponent<HitboxDriver3D>();
            hitbox.State.BeginWindow(1f);

            int outerSeen = 0;
            int innerSeen = 0;
            bool triggeredInner = false;
            hitbox.QueryBox(Vector3.zero, new Vector3(2f, 2f, 2f), Quaternion.identity, _ =>
            {
                outerSeen++;
                if (!triggeredInner)
                {
                    triggeredInner = true;
                    hitbox.QueryBox(Vector3.zero, new Vector3(2f, 2f, 2f), Quaternion.identity, _ => innerSeen++);
                }
            });
            Assert.That(outerSeen, Is.GreaterThanOrEqualTo(2));
            Assert.That(innerSeen, Is.GreaterThanOrEqualTo(2));

            // Fresh HitboxDriver3D genuinely tests 2 -> 4 -> 8 auto-grow, hard MaxBufferCapacity=2 truncation, and reentrant LastQueryTruncated preservation
            for (int i = 0; i < 4; i++)
            {
                var extra = new GameObject($"T3D_Extra_{i}");
                owned.Add(extra);
                extra.AddComponent<BoxCollider>().size = new Vector3(2f, 2f, 2f);
            }
            Physics.SyncTransforms();

            var growGo = new GameObject("Hitbox3D_Grow");
            owned.Add(growGo);
            var growHb = growGo.AddComponent<HitboxDriver3D>();
            growHb.InitialBufferCapacity = 2;
            growHb.MaxBufferCapacity = 16;
            growHb.State.BeginWindow(1f);
            var allHits = new List<Collider>();
            int total = growHb.QueryBox(Vector3.zero, new Vector3(2f, 2f, 2f), Quaternion.identity, allHits.Add);
            Assert.That(total, Is.GreaterThanOrEqualTo(6));
            Assert.That(allHits.Count, Is.EqualTo(total));
            Assert.That(growHb.LastQueryTruncated, Is.False);

            // Hard cap = 2 truncates even after buffer previously grew, and inner non-truncated query preserves outer LastQueryTruncated == true
            growHb.MaxBufferCapacity = 2;
            bool ranInner = false;
            int capped = growHb.QueryBox(Vector3.zero, new Vector3(2f, 2f, 2f), Quaternion.identity, _ =>
            {
                if (!ranInner)
                {
                    ranInner = true;
                    growHb.QueryBox(new Vector3(999f, 0f, 0f), Vector3.one, Quaternion.identity, null);
                }
            });
            Assert.That(capped, Is.EqualTo(2));
            Assert.That(growHb.LastQueryTruncated, Is.True);

            // ParryDriver3D sibling collider duplicate-Enter suppression (without area filter)
            var defGo = new GameObject("ParrySibDef3D");
            var atkGo = new GameObject("ParrySibAtk3D");
            owned.Add(defGo);
            owned.Add(atkGo);
            var defP = defGo.AddComponent<ParryDriver3D>();
            var atkP = atkGo.AddComponent<ParryDriver3D>();
            defP.BeginBoxWindow(Vector3.zero, new Vector3(2f, 2f, 2f), CombatParryKind.ParryWeapon, new CombatActorId(1), false);
            atkP.BeginBoxWindow(Vector3.zero, new Vector3(2f, 2f, 2f), CombatParryKind.MeleeAttack, new CombatActorId(2), false);
            defGo.AddComponent<SphereCollider>().radius = 5f; // sibling collider
            Physics.SyncTransforms();

            int matchCount = 0;
            defP.OnParryMatched += (_, _) => matchCount++;
            defP.HandleTriggerStay(atkP.ParryCollider);  // sibling Stay arrives before first Enter without areaFilter
            defP.HandleTriggerEnter(atkP.ParryCollider);
            defP.HandleTriggerEnter(atkP.ParryCollider); // duplicate Enter from sibling collider
            Assert.That(matchCount, Is.EqualTo(1));
        }
    }
}
