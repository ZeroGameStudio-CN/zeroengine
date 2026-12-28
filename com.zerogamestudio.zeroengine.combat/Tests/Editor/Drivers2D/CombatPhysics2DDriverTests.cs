using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Core;
using ZeroEngine.Combat.Physics2D;

namespace ZeroEngine.Combat.Tests.Physics2D
{
    public sealed class CombatPhysics2DDriverTests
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

        private sealed class RebindingDriver : HurtboxDriver2D
        {
            public void DisableForTest() => base.OnDisable();
        }

        [Test]
        public void OwnedHurtbox_ReentrantRebindDuringDisableOnlyClearsTheOldPipeline()
        {
            var go = new GameObject("Rebinding hurtbox");
            owned.Add(go);
            var hurtbox = go.AddComponent<RebindingDriver>();
            var old = hurtbox.Pipeline;
            var replacement = new DamagePipeline();
            old.Dodge.SetSource(this, true);
            old.Immunity.SetSource(this);
            replacement.Immunity.SetSource(this);
            old.Dodge.EffectiveDodgeChanged += _ => hurtbox.BindPipeline(replacement);
            hurtbox.DisableForTest();
            Assert.AreSame(replacement, hurtbox.Pipeline);
            Assert.IsFalse(old.Immunity.IsImmune);
            Assert.IsTrue(replacement.Immunity.IsImmune);
        }

        [Test]
        public void HurtboxParryAndHitbox2D_SyncCollidersFilterAreaAndBuildAnticipation()
        {
            var go = new GameObject("Hurtbox2DTarget");
            owned.Add(go);
            var hurtbox = go.AddComponent<HurtboxDriver2D>();
            hurtbox.ConfigureBoxBounds(Vector2.zero, new Vector2(2f, 2f), isTrigger: true);
            Assert.That(hurtbox.HurtboxCollider, Is.Not.Null);
            Assert.That(hurtbox.HurtboxCollider.enabled, Is.True);

            var tok = new object();
            hurtbox.Pipeline.Dodge.SetSource(tok, true);
            Assert.That(hurtbox.HurtboxCollider.enabled, Is.False);
            hurtbox.Pipeline.Dodge.ClearSource(tok);
            Assert.That(hurtbox.HurtboxCollider.enabled, Is.True);

            var sink = new SimpleSink();
            var res = hurtbox.ApplyHit(DamageApplicationRequest.CreateDefault(30f, new CombatActorId(1)), sink);
            Assert.That(res.Processed, Is.True);
            Assert.That(sink.CurrentHealth, Is.EqualTo(70f).Within(0.001f));

            // ParryDriver2D area filter, version dedup, and disabled rejection
            var defGo = new GameObject("ParryDef2D");
            var atkGo = new GameObject("ParryAtk2D");
            owned.Add(defGo);
            owned.Add(atkGo);
            var defParry = defGo.AddComponent<ParryDriver2D>();
            var atkParry = atkGo.AddComponent<ParryDriver2D>();
            defParry.BeginBoxWindow(Vector2.zero, Vector2.one, CombatParryKind.ParryWeapon, new CombatActorId(1), false);
            atkParry.BeginBoxWindow(Vector2.zero, Vector2.one, CombatParryKind.MeleeAttack, new CombatActorId(2), false);
            defParry.SetAreaFilter(_ => false);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.False);
            defParry.SetAreaFilter(_ => true);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.True);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: true), Is.False);
            atkParry.SetColliderEnabled(false);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.False);

            // Inactive child GameObject hosting parryCollider must be rejected even if collider.enabled is true
            atkParry.SetColliderEnabled(true);
            atkGo.SetActive(false);
            Assert.That(defParry.EvaluateOverlap(atkParry, isStaying: false), Is.False);
            atkGo.SetActive(true);

            // HitboxDriver2D query & anticipation volume
            var hitGo = new GameObject("Hitbox2D");
            owned.Add(hitGo);
            var hitbox = hitGo.AddComponent<HitboxDriver2D>();
            Assert.That(hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, null), Is.EqualTo(0),
                "Inactive hitbox must not query Physics2D.");
            hitbox.State.BeginWindow(1f);
            UnityEngine.Physics2D.SyncTransforms();
            var found = new List<Collider2D>();
            int hitCount = hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, found.Add);
            Assert.That(hitCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(found, Contains.Item(hurtbox.HurtboxCollider));

            var vol = hitbox.BuildBoxAnticipation(new Vector2(1f, 2f), new Vector2(3f, 1.5f), Quaternion.identity, 0.2f);
            Assert.That(vol.IsValid, Is.True);
            Assert.That(vol.SpaceMode, Is.EqualTo(CombatSpaceMode.Planar2D));
            Assert.That(vol.Size.X, Is.EqualTo(3f).Within(0.001f));
        }

        [Test]
        public void HurtboxDriver2D_SharedPipeline_DisablingSubZoneDoesNotClearSharedDodgeOrImmunity()
        {
            var shared = new DamagePipeline(new CombatActorId(99));
            var bodyGo = new GameObject("Body2D");
            var wingGo = new GameObject("Wing2D");
            owned.Add(bodyGo);
            owned.Add(wingGo);

            var body = bodyGo.AddComponent<HurtboxDriver2D>();
            var wing = wingGo.AddComponent<HurtboxDriver2D>();
            body.ConfigureBoxBounds(Vector2.zero, Vector2.one);
            wing.ConfigureBoxBounds(Vector2.zero, Vector2.one);
            body.BindPipeline(shared, takeOwnership: false);
            wing.BindPipeline(shared, takeOwnership: false);

            var dodgeTok = new object();
            var immuneTok = new object();
            shared.Dodge.SetSource(dodgeTok, true);
            shared.Immunity.SetSource(immuneTok, showVisual: true);
            Assert.That(body.HurtboxCollider.enabled, Is.False);
            Assert.That(wing.HurtboxCollider.enabled, Is.False);

            wingGo.SetActive(false);
            Assert.That(shared.Dodge.EffectiveDodge, Is.True, "Disabling non-owning sub-hurtbox must preserve shared dodge.");
            Assert.That(shared.Immunity.IsImmune, Is.True, "Disabling non-owning sub-hurtbox must preserve shared immunity.");
            Assert.That(body.HurtboxCollider.enabled, Is.False);
            Assert.That(wing.HurtboxCollider.enabled, Is.False);

            // Clearing shared dodge & hitting body while wing is disabled must NOT re-enable wing collider or fire wing events
            int wingHitEvents = 0;
            wing.OnHitResolved += _ => wingHitEvents++;
            shared.Dodge.ClearSource(dodgeTok);
            shared.Immunity.ClearSource(immuneTok);
            Assert.That(body.HurtboxCollider.enabled, Is.True);
            Assert.That(wing.HurtboxCollider.enabled, Is.False);
            body.ApplyHit(DamageApplicationRequest.CreateDefault(10f, new CombatActorId(1)), new SimpleSink());
            Assert.That(wingHitEvents, Is.EqualTo(0));

            wingGo.SetActive(true);
            wing.SyncColliderState();
            Assert.That(wing.HurtboxCollider.enabled, Is.True);
        }

        [Test]
        public void HitboxDriver2D_ReentrantQueryAndPlanarQuaternionProjection_WorkSafely()
        {
            var t1 = new GameObject("T2D_1");
            var t2 = new GameObject("T2D_2");
            var hitGo = new GameObject("Hitbox2D_Reentrant");
            owned.Add(t1);
            owned.Add(t2);
            owned.Add(hitGo);

            t1.AddComponent<BoxCollider2D>().size = new Vector2(2f, 2f);
            t2.AddComponent<BoxCollider2D>().size = new Vector2(2f, 2f);
            UnityEngine.Physics2D.SyncTransforms();

            var hitbox = hitGo.AddComponent<HitboxDriver2D>();
            hitbox.State.BeginWindow(1f);

            int outerSeen = 0;
            int innerSeen = 0;
            bool triggeredInner = false;
            hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, _ =>
            {
                outerSeen++;
                if (!triggeredInner)
                {
                    triggeredInner = true;
                    hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, _ => innerSeen++);
                }
            });
            Assert.That(outerSeen, Is.GreaterThanOrEqualTo(2));
            Assert.That(innerSeen, Is.GreaterThanOrEqualTo(2));

            // 3D tilt quaternion projects cleanly to valid planar Z rotation in 2D
            var vol = hitbox.BuildBoxAnticipation(Vector2.zero, new Vector2(2f, 1f), Quaternion.Euler(90f, 45f, 30f), 0.2f);
            Assert.That(vol.IsValid, Is.True);
            Assert.That(vol.Rotation.IsPlanarZRotation(), Is.True);

            // 2D capsule query parity
            var capHits = new List<Collider2D>();
            int capCount = hitbox.QueryCapsule(Vector2.zero, new Vector2(2f, 4f), CapsuleDirection2D.Vertical, 0f, capHits.Add);
            Assert.That(capCount, Is.GreaterThanOrEqualTo(2));

            // ParryDriver2D sibling collider duplicate-Enter suppression (without area filter)
            var defGo = new GameObject("ParrySibDef2D");
            var atkGo = new GameObject("ParrySibAtk2D");
            owned.Add(defGo);
            owned.Add(atkGo);
            var defP = defGo.AddComponent<ParryDriver2D>();
            var atkP = atkGo.AddComponent<ParryDriver2D>();
            defP.BeginBoxWindow(Vector2.zero, new Vector2(2f, 2f), CombatParryKind.ParryWeapon, new CombatActorId(1), false);
            atkP.BeginBoxWindow(Vector2.zero, new Vector2(2f, 2f), CombatParryKind.MeleeAttack, new CombatActorId(2), false);
            defGo.AddComponent<CircleCollider2D>().radius = 5f; // sibling collider
            UnityEngine.Physics2D.SyncTransforms();

            int matchCount = 0;
            defP.OnParryMatched += (_, _) => matchCount++;
            defP.HandleTriggerStay(atkP.ParryCollider);  // sibling Stay arrives before first Enter without areaFilter
            defP.HandleTriggerEnter(atkP.ParryCollider);
            defP.HandleTriggerEnter(atkP.ParryCollider); // duplicate Enter from sibling collider
            Assert.That(matchCount, Is.EqualTo(1));

            // HitboxDriver2D suppresses Physics2D queries while suspended, stops mid-dispatch on suspend, and does not resurrect after EndWindow
            hitbox.State.SetSuspended(true);
            Assert.That(hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, null), Is.EqualTo(0));
            hitbox.State.SetSuspended(false);
            int dispatchedBeforeSuspend = 0;
            hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, _ =>
            {
                dispatchedBeforeSuspend++;
                hitbox.State.SetSuspended(true);
            });
            Assert.That(dispatchedBeforeSuspend, Is.EqualTo(1), "Suspending mid-query must immediately stop dispatching remaining candidates.");
            hitbox.State.SetSuspended(false);
            Assert.That(hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, null), Is.GreaterThanOrEqualTo(2));
            hitbox.State.SetSuspended(true);
            hitbox.State.EndWindow();
            hitbox.State.SetSuspended(false);
            Assert.That(hitbox.QueryBox(Vector2.zero, new Vector2(4f, 4f), 0f, null), Is.EqualTo(0));
        }
    }
}
