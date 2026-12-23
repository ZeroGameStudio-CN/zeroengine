using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Combat.Editor;
using ZeroEngine.Combat.MultiPart;

namespace ZeroEngine.Combat.Tests.MultiPart
{
    public sealed class MultiPartRigValidatorTests
    {
        private readonly List<Object> created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = created.Count - 1; i >= 0; i--)
            {
                if (created[i]) Object.DestroyImmediate(created[i]);
            }
            created.Clear();
        }

        private GameObject CreateGo(string name, Transform parent = null)
        {
            var go = new GameObject(name);
            if (parent) go.transform.SetParent(parent, false);
            else created.Add(go);
            return go;
        }

        private MultiPartRosterConfig CreateRoster()
        {
            var roster = ScriptableObject.CreateInstance<MultiPartRosterConfig>();
            created.Add(roster);
            roster.Configure(
                "test_boss",
                0.5f,
                0.7f,
                new[]
                {
                    new PartSlotConfig { SlotId = "body", GroupId = "core", Role = PartRole.Core, InitialAnchorId = "init", HomeAnchorId = "home" },
                    new PartSlotConfig { SlotId = "hand_l", GroupId = "hands", Role = PartRole.Destructible },
                    new PartSlotConfig { SlotId = "sword_1", GroupId = "swords", Role = PartRole.Weapon }
                },
                new[]
                {
                    new PartInterruptRuleConfig
                    {
                        RuleId = "hand_broken",
                        TargetStateKey = "Phase2",
                        Priority = 1,
                        ActivePhases = new List<int> { 0 },
                        Condition = new PartConditionConfig
                        {
                            AnyOfGroups = new List<PartConditionGroupConfig>
                            {
                                new()
                                {
                                    AllClauses = new List<PartConditionClauseConfig>
                                    {
                                        new() { Kind = PartConditionKind.SlotBroken, TargetKey = "hand_l" }
                                    }
                                }
                            }
                        }
                    }
                });
            return roster;
        }

        [Test]
        public void ValidateRig2D_UnsimulatedRootRigidbody_FlagsChildCollidersWithExactOwnership()
        {
            var roster = CreateRoster();
            var root = CreateGo("BossRoot");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = false;

            var body = CreateGo("Body", root.transform);
            var bodyCombat = CreateGo("Combat", body.transform);
            var bodyCol = bodyCombat.AddComponent<BoxCollider2D>();
            bodyCol.size = new Vector2(4f, 4f);
            bodyCol.isTrigger = true;

            var hand = CreateGo("Hand_L", root.transform);
            var handCombat = CreateGo("Combat", hand.transform);
            var handPlatform = CreateGo("Platform", hand.transform);
            var platCol = handPlatform.AddComponent<BoxCollider2D>();
            platCol.size = new Vector2(5f, 3f);

            var sword = CreateGo("Sword_1", root.transform);
            var swordTrig = CreateGo("DamageTrigger", sword.transform);
            var trigCol = swordTrig.AddComponent<BoxCollider2D>();
            trigCol.size = new Vector2(1f, 5f);
            trigCol.isTrigger = true;
            trigCol.enabled = false;

            var initAnchor = CreateGo("InitAnchor", root.transform);
            var homeAnchor = CreateGo("HomeAnchor", root.transform);

            var issues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                IsRuntimeInstance = false,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.Damageable | PartPhysicsCapability.SolidPlatform, new[]
                    {
                        new MultiPartColliderDescriptor(handCombat.transform, collider: null, createdAtRuntime: true, hasValidAuthoredSize: true, purpose: "DamageReceiver"),
                        new MultiPartColliderDescriptor(handPlatform.transform, platCol, requireNonTrigger: true, purpose: "Platform")
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger, new[]
                    {
                        new MultiPartColliderDescriptor(swordTrig.transform, trigCol, disabledByDefault: true, purpose: "MeleeTrigger")
                    })
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", initAnchor.transform),
                    new MultiPartAnchorDescriptor("home", homeAnchor.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            });

            var unsimulated = issues.Where(i => i.Code == "PHYSICS2D_BODY_UNSIMULATED").ToArray();
            Assert.That(unsimulated.Length, Is.EqualTo(4));
            Assert.That(unsimulated.All(i => i.OwningBodyPath == "BossRoot"), Is.True);
            Assert.That(unsimulated.Select(i => i.SlotId).Distinct(), Is.EquivalentTo(new[] { "body", "hand_l", "sword_1" }));
        }

        [Test]
        public void ValidateRig2D_IndependentSimulatedChildRigidbody_PassesEvenIfAncestorIsUnsimulated()
        {
            var roster = CreateRoster();
            var root = CreateGo("BossRoot");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = false;

            // Body, Hand, Sword each own a simulated Kinematic Rigidbody2D -> nearest owning RB is simulated.
            var body = CreateGo("Body", root.transform);
            var bodyRb = body.AddComponent<Rigidbody2D>();
            bodyRb.bodyType = RigidbodyType2D.Kinematic;
            bodyRb.simulated = true;
            var bodyCombat = CreateGo("Combat", body.transform);
            var bodyCol = bodyCombat.AddComponent<BoxCollider2D>();
            bodyCol.size = new Vector2(4f, 4f);

            var hand = CreateGo("Hand_L", root.transform);
            var handRb = hand.AddComponent<Rigidbody2D>();
            handRb.bodyType = RigidbodyType2D.Kinematic;
            handRb.simulated = true;
            var handCombat = CreateGo("Combat", hand.transform);
            var handPlatform = CreateGo("Platform", hand.transform);
            var platCol = handPlatform.AddComponent<BoxCollider2D>();
            platCol.size = new Vector2(5f, 3f);

            var sword = CreateGo("Sword_1", root.transform);
            var swordRb = sword.AddComponent<Rigidbody2D>();
            swordRb.bodyType = RigidbodyType2D.Kinematic;
            swordRb.simulated = true;
            var swordTrig = CreateGo("DamageTrigger", sword.transform);
            var trigCol = swordTrig.AddComponent<BoxCollider2D>();
            trigCol.size = new Vector2(1f, 5f);
            trigCol.isTrigger = true;
            trigCol.enabled = false;

            var initAnchor = CreateGo("InitAnchor", root.transform);
            var homeAnchor = CreateGo("HomeAnchor", root.transform);

            var issues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                IsRuntimeInstance = false,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.Damageable | PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(handCombat.transform, collider: null, createdAtRuntime: true, hasValidAuthoredSize: true, purpose: "DamageReceiver"),
                        new MultiPartColliderDescriptor(handPlatform.transform, platCol, requireNonTrigger: true, purpose: "Platform")
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(swordTrig.transform, trigCol, disabledByDefault: true, purpose: "MeleeTrigger")
                    })
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", initAnchor.transform),
                    new MultiPartAnchorDescriptor("home", homeAnchor.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            });

            Assert.That(issues, Is.Empty);
        }

        [Test]
        public void ValidateRig2D_AllowsStaticNoRigidbodyColliders_AndDistinguishesPrefabVsRuntimeMissingCollider()
        {
            var roster = CreateRoster();
            var root = CreateGo("StaticBossRoot"); // No Rigidbody2D anywhere -> legal static colliders.

            var body = CreateGo("Body", root.transform);
            var bodyCombat = CreateGo("Combat", body.transform);

            var hand = CreateGo("Hand_L", root.transform);
            var handPlatform = CreateGo("Platform", hand.transform);
            var platCol = handPlatform.AddComponent<BoxCollider2D>();
            platCol.size = new Vector2(5f, 3f);

            var sword = CreateGo("Sword_1", root.transform);
            var swordTrig = CreateGo("DamageTrigger", sword.transform);
            var trigCol = swordTrig.AddComponent<BoxCollider2D>();
            trigCol.size = new Vector2(1f, 5f);
            trigCol.isTrigger = true;
            trigCol.enabled = false;

            var initAnchor = CreateGo("InitAnchor", root.transform);
            var homeAnchor = CreateGo("HomeAnchor", root.transform);

            var request = new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                IsRuntimeInstance = false,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, collider: null, createdAtRuntime: true, hasValidAuthoredSize: true, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform, new[]
                    {
                        new MultiPartColliderDescriptor(handPlatform.transform, platCol, requireNonTrigger: true, purpose: "Platform")
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger, new[]
                    {
                        new MultiPartColliderDescriptor(swordTrig.transform, trigCol, disabledByDefault: true, purpose: "MeleeTrigger")
                    })
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", initAnchor.transform),
                    new MultiPartAnchorDescriptor("home", homeAnchor.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            };

            Assert.That(MultiPartRigValidator.ValidateRig2D(request), Is.Empty,
                "Prefab-mode validation must allow runtime-created colliders, static colliders without RB2D, and default-disabled triggers.");

            request.IsRuntimeInstance = true;
            var runtimeIssues = MultiPartRigValidator.ValidateRig2D(request);
            Assert.That(runtimeIssues.Exists(i => i.Code == "COLLIDER_MISSING" && i.SlotId == "body"), Is.True,
                "Runtime validation must flag a CreatedAtRuntime collider that was never instantiated.");
        }

        [Test]
        public void ValidateRig2D_CatchesMissingBindingsIndependentMotionViolationsAndZeroSizedColliders()
        {
            var roster = CreateRoster();
            var root = CreateGo("BrokenRoot");

            var body = CreateGo("Body", root.transform);
            var bodyRb = body.AddComponent<Rigidbody2D>();
            bodyRb.bodyType = RigidbodyType2D.Static;
            bodyRb.simulated = true;
            var bodyCol = body.AddComponent<BoxCollider2D>();
            bodyCol.size = Vector2.zero;
            bodyCol.isTrigger = true;

            var issues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.IndependentMotion | PartPhysicsCapability.SolidPlatform, new[]
                    {
                        new MultiPartColliderDescriptor(body.transform, bodyCol, requireNonTrigger: true, hasValidAuthoredSize: false, purpose: "Platform")
                    })
                },
                AnchorBindings = new MultiPartAnchorDescriptor[0],
                BoundInterruptStateKeys = new string[0]
            });

            Assert.That(issues.Exists(i => i.Code == "PART_INDEPENDENT_RB2D_STATIC"), Is.True);
            Assert.That(issues.Count(i => i.Code == "COLLIDER_ZERO_SIZE"), Is.EqualTo(1), "Should emit single merged COLLIDER_ZERO_SIZE.");
            Assert.That(issues.Exists(i => i.Code == "COLLIDER_UNEXPECTED_TRIGGER"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "PART_MISSING_SOLID_COLLIDER"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "SLOT_MISSING_BINDING" && i.SlotId == "hand_l"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "ROSTER_ANCHOR_UNBOUND"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "INTERRUPT_STATE_UNBOUND"), Is.True);
        }

        [Test]
        public void ValidateRig2D_ExplicitDescriptorsEnforceSolidPlatformAndAttackTriggerCapabilities()
        {
            var roster = CreateRoster();
            var root = CreateGo("CapRoot");

            var body = CreateGo("Body", root.transform);
            var bodyCol = body.AddComponent<BoxCollider2D>();
            bodyCol.size = new Vector2(2f, 2f);
            bodyCol.isTrigger = true;

            var hand = CreateGo("Hand_L", root.transform);
            var handOnlyTrigger = hand.AddComponent<BoxCollider2D>();
            handOnlyTrigger.size = new Vector2(4f, 2f);
            handOnlyTrigger.isTrigger = true;

            var sword = CreateGo("Sword_1", root.transform);
            var swordSolid = sword.AddComponent<BoxCollider2D>();
            swordSolid.size = new Vector2(1f, 5f);
            swordSolid.isTrigger = false;
            swordSolid.enabled = false;

            var issues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(body.transform, bodyCol)
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform, new[]
                    {
                        new MultiPartColliderDescriptor(hand.transform, handOnlyTrigger)
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger, new[]
                    {
                        new MultiPartColliderDescriptor(sword.transform, swordSolid, disabledByDefault: true, requireTrigger: true)
                    })
                }
            });

            Assert.That(issues.Exists(i => i.Code == "PART_MISSING_SOLID_COLLIDER" && i.SlotId == "hand_l"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "PART_MISSING_TRIGGER_COLLIDER" && i.SlotId == "sword_1"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "COLLIDER_EXPECTED_TRIGGER" && i.SlotId == "sword_1"), Is.True);
        }

        [Test]
        public void ValidateRig2D_MismatchedDescriptorTransform_UsesActualColliderOwnershipAndFlagsMismatch()
        {
            var roster = CreateRoster();
            var root = CreateGo("MismatchRoot");

            var simNode = CreateGo("SimNode", root.transform);
            var simRb = simNode.AddComponent<Rigidbody2D>();
            simRb.bodyType = RigidbodyType2D.Kinematic;
            simRb.simulated = true;

            var unsimNode = CreateGo("UnsimNode", root.transform);
            var unsimRb = unsimNode.AddComponent<Rigidbody2D>();
            unsimRb.bodyType = RigidbodyType2D.Kinematic;
            unsimRb.simulated = false;
            var actualCol = unsimNode.AddComponent<BoxCollider2D>();
            actualCol.size = new Vector2(3f, 3f);

            var hand = CreateGo("Hand_L", root.transform);
            var sword = CreateGo("Sword_1", root.transform);

            var issues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", simNode.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(simNode.transform, actualCol, purpose: "MismatchedHurtbox")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.None),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.None)
                }
            });

            Assert.That(issues.Exists(i => i.Code == "COLLIDER_TRANSFORM_MISMATCH" && i.SlotId == "body"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "PHYSICS2D_BODY_UNSIMULATED" && i.SlotId == "body" && i.OwningBodyPath == "MismatchRoot/UnsimNode"), Is.True);
        }

        [Test]
        public void ValidateRig2D_RuntimeInactiveAncestor_FlagsInactiveInHierarchy_WhileAllowingPrefabAndDisabledByDefault()
        {
            var roster = CreateRoster();
            var root = CreateGo("ActiveRoot");

            var body = CreateGo("Body", root.transform);
            var bodyCombat = CreateGo("Combat", body.transform);
            var bodyCol = bodyCombat.AddComponent<BoxCollider2D>();
            bodyCol.size = new Vector2(4f, 4f);
            bodyCol.isTrigger = true;
            body.SetActive(false);

            var hand = CreateGo("Hand_L", root.transform);
            var platCol = hand.AddComponent<BoxCollider2D>();
            platCol.size = new Vector2(5f, 3f);

            var sword = CreateGo("Sword_1", root.transform);
            var trigCol = sword.AddComponent<BoxCollider2D>();
            trigCol.size = new Vector2(1f, 5f);
            trigCol.isTrigger = true;
            trigCol.enabled = false;
            sword.SetActive(false);

            var request = new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                IsRuntimeInstance = false,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger)
                }
            };

            Assert.That(MultiPartRigValidator.ValidateRig2D(request), Is.Empty,
                "Prefab-mode auto-discovery must not false-positive on inactive nodes or disabled-by-default attack triggers.");

            request.IsRuntimeInstance = true;
            var runtimeIssues = MultiPartRigValidator.ValidateRig2D(request);
            Assert.That(runtimeIssues.Exists(i => i.Code == "COLLIDER_INACTIVE_IN_HIERARCHY" && i.SlotId == "body"), Is.True,
                "Runtime validation must catch an enabled collider under an inactive ancestor.");
            Assert.That(runtimeIssues.Exists(i => i.Code == "COLLIDER_INACTIVE_IN_HIERARCHY" && i.SlotId == "sword_1"), Is.False,
                "Disabled-by-default attack triggers must not false-positive when inactive at runtime.");
        }

        [Test]
        public void ValidateRig2D_CoversAutoDiscoveryDynamicBodyDuplicatesNullInputsAndNonFiniteSizes()
        {
            Assert.That(MultiPartRigValidator.ValidateRig2D(null).Exists(i => i.Code == "REQUEST_NULL"), Is.True);
            Assert.That(MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest()).Exists(i => i.Code == "RIG_ROOT_NULL"), Is.True);

            Assert.That(MultiPartRigValidator.HasValidSize2D(new Vector2(float.PositiveInfinity, 2f)), Is.False);
            Assert.That(MultiPartRigValidator.HasValidSize2D(new Vector2(float.NaN, 2f)), Is.False);
            Assert.That(MultiPartRigValidator.HasValidSize2D(new Vector2(-1f, 2f)), Is.False);
            Assert.That(MultiPartRigValidator.HasValidSize2D(Vector2.zero), Is.False);
            Assert.That(MultiPartRigValidator.HasValidSize2D(new Vector2(2f, 2f)), Is.True);

            var roster = CreateRoster();
            var root = CreateGo("EdgeRoot");

            var body = CreateGo("Body", root.transform);
            var bodyRb = body.AddComponent<Rigidbody2D>();
            bodyRb.bodyType = RigidbodyType2D.Dynamic;
            bodyRb.simulated = true;
            var bodyPoly = body.AddComponent<PolygonCollider2D>();
            bodyPoly.pathCount = 0;

            var hand = CreateGo("Hand_L", root.transform);
            var handRb = hand.AddComponent<Rigidbody2D>();
            handRb.bodyType = RigidbodyType2D.Dynamic;
            handRb.simulated = true;
            var handPlat = hand.AddComponent<BoxCollider2D>();
            handPlat.size = new Vector2(4f, 2f);

            var sword = CreateGo("Sword_1", root.transform);
            var swordRb = sword.AddComponent<Rigidbody2D>();
            swordRb.bodyType = RigidbodyType2D.Kinematic;
            swordRb.simulated = true;
            var swordTrig = sword.AddComponent<BoxCollider2D>();
            swordTrig.size = new Vector2(1f, 5f);
            swordTrig.isTrigger = true;
            swordTrig.enabled = false;

            var anchorA = CreateGo("AnchorA", root.transform);

            var issues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable | PartPhysicsCapability.IndependentMotion),
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.IndependentMotion),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion)
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", anchorA.transform),
                    new MultiPartAnchorDescriptor("init", anchorA.transform),
                    new MultiPartAnchorDescriptor("home", anchorA.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            });

            Assert.That(issues.Count(i => i.Code == "COLLIDER_ZERO_SIZE" && i.SlotId == "body"), Is.EqualTo(1),
                "Auto-discovered zero-size collider must emit exactly one COLLIDER_ZERO_SIZE error.");
            Assert.That(issues.Exists(i => i.Code == "SLOT_DUPLICATE_BINDING" && i.SlotId == "body"), Is.True);
            Assert.That(issues.Exists(i => i.Code == "ANCHOR_DUPLICATE_ID"), Is.True);
            Assert.That(issues.Exists(i => i.SlotId == "hand_l"), Is.False, "Dynamic IndependentMotion SolidPlatform auto-discovery must pass cleanly.");
            Assert.That(issues.Exists(i => i.SlotId == "sword_1"), Is.False, "Kinematic IndependentMotion AttackTrigger auto-discovery must pass cleanly.");
        }

        [Test]
        public void ValidateRig2D_RejectsConflictingTriggerRequirements_EnabledInactiveAutoTrigger_AndDegenerateGeometry()
        {
            var roster = CreateRoster();
            var root = CreateGo("StrictEdgeRoot");

            // 1. Conflicting RequireTrigger + RequireNonTrigger on CreatedAtRuntime descriptor must fail and NOT satisfy either capability.
            var body = CreateGo("Body", root.transform);
            var bodyNode = CreateGo("ConflictNode", body.transform);

            // 2. Degenerate collinear PolygonCollider2D and zero-length EdgeCollider2D must fail COLLIDER_ZERO_SIZE.
            var hand = CreateGo("Hand_L", root.transform);
            var collinearPoly = hand.AddComponent<PolygonCollider2D>();
            collinearPoly.SetPath(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(2f, 0f) });
            var zeroEdge = hand.AddComponent<EdgeCollider2D>();
            zeroEdge.points = new[] { new Vector2(1f, 1f), new Vector2(1f, 1f) };

            // 3. Auto-discovered AttackTrigger that is enabled=true under an inactive ancestor at runtime must be flagged inactive!
            var sword = CreateGo("Sword_1", root.transform);
            var activeTrig = sword.AddComponent<BoxCollider2D>();
            activeTrig.size = new Vector2(1f, 4f);
            activeTrig.isTrigger = true;
            activeTrig.enabled = true;
            sword.SetActive(false);

            var prefabIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                IsRuntimeInstance = false,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.AttackTrigger, new[]
                    {
                        new MultiPartColliderDescriptor(bodyNode.transform, collider: null, createdAtRuntime: true, requireNonTrigger: true, requireTrigger: true, purpose: "Conflict")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger)
                }
            });

            Assert.That(prefabIssues.Exists(i => i.Code == "COLLIDER_CONFLICTING_TRIGGER_REQUIREMENTS" && i.SlotId == "body"), Is.True);
            Assert.That(prefabIssues.Exists(i => i.Code == "PART_MISSING_SOLID_COLLIDER" && i.SlotId == "body"), Is.True);
            Assert.That(prefabIssues.Exists(i => i.Code == "PART_MISSING_TRIGGER_COLLIDER" && i.SlotId == "body"), Is.True);
            Assert.That(prefabIssues.Count(i => i.Code == "COLLIDER_ZERO_SIZE" && i.SlotId == "hand_l"), Is.EqualTo(2),
                "Both collinear PolygonCollider2D and zero-length EdgeCollider2D must fail COLLIDER_ZERO_SIZE.");

            var runtimeIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                IsRuntimeInstance = true,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.None),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.None),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger)
                }
            });

            Assert.That(runtimeIssues.Exists(i => i.Code == "COLLIDER_INACTIVE_IN_HIERARCHY" && i.SlotId == "sword_1"), Is.True,
                "Auto-discovered enabled AttackTrigger under an inactive ancestor at runtime must be flagged.");
        }

        [Test]
        public void ValidateRig2D_RequireCoreSlotOnRoot_AndDisallowedSplitSlotTransforms_EnforceUnifiedEntityRoot()
        {
            var roster = CreateRoster();
            var root = CreateGo("BossRoot");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = true;

            var core = CreateGo("Core", root.transform);
            var bodyCombat = CreateGo("Combat", core.transform);
            var bodyCol = bodyCombat.AddComponent<BoxCollider2D>();
            bodyCol.size = new Vector2(4f, 4f);
            bodyCol.isTrigger = true;

            var hand = CreateGo("Hand_L", root.transform);
            var handRb = hand.AddComponent<Rigidbody2D>();
            handRb.bodyType = RigidbodyType2D.Kinematic;
            handRb.simulated = true;
            var handCol = hand.AddComponent<BoxCollider2D>();
            handCol.size = new Vector2(4f, 2f);

            var sword = CreateGo("Sword_1", root.transform);
            var swordRb = sword.AddComponent<Rigidbody2D>();
            swordRb.bodyType = RigidbodyType2D.Kinematic;
            swordRb.simulated = true;
            var swordTrig = sword.AddComponent<BoxCollider2D>();
            swordTrig.size = new Vector2(1f, 5f);
            swordTrig.isTrigger = true;
            swordTrig.enabled = false;

            var initAnchor = CreateGo("InitAnchor", root.transform);
            var homeAnchor = CreateGo("HomeAnchor", root.transform);

            // Binding Core child as the body slot splits Core away from Root -> must fail both checks.
            var splitIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                RequireCoreSlotOnRoot = true,
                DisallowedSplitSlotTransforms = new[] { core.transform },
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", core.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(hand.transform, handCol, requireNonTrigger: true, purpose: "Platform")
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(sword.transform, swordTrig, disabledByDefault: true, requireTrigger: true, purpose: "MeleeTrigger")
                    })
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", initAnchor.transform),
                    new MultiPartAnchorDescriptor("home", homeAnchor.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            });

            Assert.That(splitIssues.Exists(i => i.Code == "CORE_SLOT_NOT_RIG_ROOT" && i.SlotId == "body"), Is.True);
            Assert.That(splitIssues.Exists(i => i.Code == "SLOT_SPLITS_ENTITY_CORE" && i.SlotId == "body"), Is.True);

            // Binding rig root directly as the body slot passes cleanly.
            var unifiedIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                RequireCoreSlotOnRoot = true,
                DisallowedSplitSlotTransforms = new[] { core.transform },
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", root.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(hand.transform, handCol, requireNonTrigger: true, purpose: "Platform")
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(sword.transform, swordTrig, disabledByDefault: true, requireTrigger: true, purpose: "MeleeTrigger")
                    })
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", initAnchor.transform),
                    new MultiPartAnchorDescriptor("home", homeAnchor.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            });

            Assert.That(unifiedIssues, Is.Empty);

            // StageRoot misbound to Root, Core, or an ancestor wrapper enclosing Core must fail STAGE_ROOT_SPLITS_ENTITY_CORE;
            // and binding a non-root slot to an ancestor wrapper enclosing Core must fail SLOT_SPLITS_ENTITY_CORE.
            var coreWrapper = CreateGo("CoreWrapper", root.transform);
            core.transform.SetParent(coreWrapper.transform, false);
            var validStage = CreateGo("StageRig", root.transform);
            hand.transform.SetParent(validStage.transform, false);
            sword.transform.SetParent(validStage.transform, false);

            var validStageIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                RequireCoreSlotOnRoot = true,
                DisallowedSplitSlotTransforms = new[] { core.transform },
                StageRoot = validStage.transform,
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", root.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(hand.transform, handCol, requireNonTrigger: true, purpose: "Platform")
                    }),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(sword.transform, swordTrig, disabledByDefault: true, requireTrigger: true, purpose: "MeleeTrigger")
                    })
                },
                AnchorBindings = new[]
                {
                    new MultiPartAnchorDescriptor("init", initAnchor.transform),
                    new MultiPartAnchorDescriptor("home", homeAnchor.transform)
                },
                BoundInterruptStateKeys = new[] { "Phase2" }
            });
            Assert.That(validStageIssues, Is.Empty, "Disjoint StageRig sibling containing only stage parts must pass.");

            foreach (Transform badStage in new[] { root.transform, core.transform, coreWrapper.transform, bodyCombat.transform })
            {
                var badStageIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
                {
                    Root = root,
                    Roster = roster,
                    RequireCoreSlotOnRoot = true,
                    DisallowedSplitSlotTransforms = new[] { core.transform },
                    StageRoot = badStage,
                    PartBindings = new[]
                    {
                        new MultiPartRigSlotBinding("body", root.transform, PartPhysicsCapability.Damageable, new[]
                        {
                            new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                        }),
                        new MultiPartRigSlotBinding("hand_l", hand.transform, PartPhysicsCapability.SolidPlatform | PartPhysicsCapability.IndependentMotion, new[]
                        {
                            new MultiPartColliderDescriptor(hand.transform, handCol, requireNonTrigger: true, purpose: "Platform")
                        }),
                        new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion, new[]
                        {
                            new MultiPartColliderDescriptor(sword.transform, swordTrig, disabledByDefault: true, requireTrigger: true, purpose: "MeleeTrigger")
                        })
                    }
                });
                Assert.That(badStageIssues.Exists(i => i.Code == "STAGE_ROOT_SPLITS_ENTITY_CORE"), Is.True,
                    $"StageRoot '{badStage.name}' must be rejected with STAGE_ROOT_SPLITS_ENTITY_CORE.");
            }

            var ancestorSlotIssues = MultiPartRigValidator.ValidateRig2D(new MultiPartRigValidationRequest
            {
                Root = root,
                Roster = roster,
                RequireCoreSlotOnRoot = true,
                DisallowedSplitSlotTransforms = new[] { core.transform },
                PartBindings = new[]
                {
                    new MultiPartRigSlotBinding("body", root.transform, PartPhysicsCapability.Damageable, new[]
                    {
                        new MultiPartColliderDescriptor(bodyCombat.transform, bodyCol, purpose: "DamageReceiver")
                    }),
                    new MultiPartRigSlotBinding("hand_l", coreWrapper.transform, PartPhysicsCapability.IndependentMotion),
                    new MultiPartRigSlotBinding("sword_1", sword.transform, PartPhysicsCapability.AttackTrigger | PartPhysicsCapability.IndependentMotion, new[]
                    {
                        new MultiPartColliderDescriptor(sword.transform, swordTrig, disabledByDefault: true, requireTrigger: true, purpose: "MeleeTrigger")
                    })
                }
            });
            Assert.That(ancestorSlotIssues.Exists(i => i.Code == "SLOT_SPLITS_ENTITY_CORE" && i.SlotId == "hand_l"), Is.True,
                "Binding a non-root slot to an ancestor wrapper containing Core must fail SLOT_SPLITS_ENTITY_CORE.");
        }
    }
}
