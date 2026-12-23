using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Combat.Editor;
using ZeroEngine.Combat.MultiPart;
using Object = UnityEngine.Object;

namespace ZeroEngine.Combat.Tests.Editor
{
    public sealed class NoOpDiscoveryProbeAdapter : IPrefabPhysics2DValidationAdapter
    {
        public static int LastInstanceAdapterIdReadCount { get; private set; }
        private int readCount;

        public NoOpDiscoveryProbeAdapter()
        {
            LastInstanceAdapterIdReadCount = 0;
        }

        public string AdapterId
        {
            get
            {
                readCount++;
                LastInstanceAdapterIdReadCount = readCount;
                return "zeroengine.tests.noop_probe";
            }
        }

        public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request)
        {
            request = null;
            return false;
        }

        public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request)
        {
            request = null;
            return false;
        }
    }

    [ExcludeFromPrefabPhysics2DAudit]
    public sealed class ExcludedDiscoveryProbeAdapter : IPrefabPhysics2DValidationAdapter
    {
        public string AdapterId => "zeroengine.tests.excluded_probe";

        public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request)
        {
            request = null;
            return false;
        }

        public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request)
        {
            request = null;
            return false;
        }
    }

    [TestFixture]
    public sealed class EntityPhysics2DValidatorTests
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

        private T CreateAsset<T>() where T : ScriptableObject
        {
            var asset = ScriptableObject.CreateInstance<T>();
            created.Add(asset);
            return asset;
        }

        [Test]
        public void ValidateEntity2D_ValidSimulatedRootWithDisabledRootBoxAndRuntimeChildHurtbox_PassesCleanly()
        {
            var root = CreateGo("StandardEntity");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = true;
            var rootBox = root.AddComponent<BoxCollider2D>();
            rootBox.enabled = false; // Matches entities whose root collider is disabled in favor of child hurtbox.

            var combat = CreateGo("Combat", root.transform);
            var inactiveLaser = CreateGo("LegacyLaser", root.transform);
            inactiveLaser.SetActive(false);
            var inactivePoly = inactiveLaser.AddComponent<PolygonCollider2D>();
            inactivePoly.SetPath(0, new[] { Vector2.zero, Vector2.zero, Vector2.zero }); // Ignored because subtree is inactive.

            var issues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(
                        combat.transform,
                        collider: null,
                        createdAtRuntime: true,
                        disabledByDefault: false,
                        requireTrigger: true,
                        hasValidAuthoredSize: MultiPartRigValidator.HasValidSize2D(new Vector2(2f, 3f)),
                        purpose: "DamageReceiver")
                }
            });

            Assert.That(issues, Is.Empty);
        }

        [Test]
        public void ValidateEntity2D_NullRequestAndNullRoot_EmitErrors()
        {
            var nullReq = EntityPhysics2DValidator.ValidateEntity2D(null);
            Assert.That(nullReq.Select(i => i.Code), Contains.Item("REQUEST_NULL"));

            var nullRoot = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest());
            Assert.That(nullRoot.Select(i => i.Code), Contains.Item("ENTITY_ROOT_NULL"));
        }

        [Test]
        public void ValidateEntity2D_MissingUnsimulatedAndStaticRootBody_AreReported()
        {
            var noRb = CreateGo("NoRb");
            var missingIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = noRb,
                RequireRootRigidbody2D = true
            });
            Assert.That(missingIssues.Select(i => i.Code), Contains.Item("ENTITY_ROOT_RB2D_MISSING"));

            var unsim = CreateGo("UnsimulatedRoot");
            var rb = unsim.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.simulated = false;
            var combat = CreateGo("Combat", unsim.transform);

            var unsimIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = unsim,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(combat.transform, createdAtRuntime: true, requireTrigger: true, purpose: "DamageReceiver")
                }
            });

            Assert.That(unsimIssues.Select(i => i.Code), Contains.Item("ENTITY_ROOT_RB2D_UNSIMULATED"));
            Assert.That(unsimIssues.Select(i => i.Code), Contains.Item("PHYSICS2D_BODY_UNSIMULATED"));
            Assert.That(unsimIssues.Select(i => i.Code), Contains.Item("ENTITY_NO_REACHABLE_COLLIDER"));

            rb.simulated = true;
            rb.bodyType = RigidbodyType2D.Static;
            var staticIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = unsim,
                RequireNonStaticRootBody = true
            });
            Assert.That(staticIssues.Select(i => i.Code), Contains.Item("ENTITY_ROOT_RB2D_STATIC"));
        }

        [Test]
        public void ValidateEntity2D_SoleExplicitColliderUnderInactiveParent_ReportsInactiveAndNoReachableCollider()
        {
            var root = CreateGo("InactiveChildHost");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = true;

            var inactiveParent = CreateGo("Core", root.transform);
            inactiveParent.SetActive(false);
            var combat = CreateGo("Combat", inactiveParent.transform);

            var issues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                IsRuntimeInstance = false,
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(
                        combat.transform,
                        collider: null,
                        createdAtRuntime: true,
                        disabledByDefault: false,
                        requireTrigger: true,
                        hasValidAuthoredSize: true,
                        purpose: "DamageReceiver")
                }
            });

            Assert.That(issues.Select(i => i.Code), Contains.Item("COLLIDER_INACTIVE_IN_HIERARCHY"));
            Assert.That(issues.Select(i => i.Code), Contains.Item("ENTITY_NO_REACHABLE_COLLIDER"));
        }

        [Test]
        public void ValidateEntity2D_UnsimulatedIntermediateAncestor_CatchesAutoDiscoveredChildCollider()
        {
            var root = CreateGo("Root");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = true;

            var mid = CreateGo("SubPart", root.transform);
            var midRb = mid.AddComponent<Rigidbody2D>();
            midRb.bodyType = RigidbodyType2D.Kinematic;
            midRb.simulated = false;

            var child = CreateGo("Hitbox", mid.transform);
            var box = child.AddComponent<BoxCollider2D>();
            box.size = new Vector2(1.5f, 1.5f);

            var issues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true
            });

            Assert.That(issues.Any(i => i.Code == "PHYSICS2D_BODY_UNSIMULATED" && i.OwningBodyPath == "Root/SubPart"), Is.True);
            Assert.That(issues.Select(i => i.Code), Contains.Item("ENTITY_NO_REACHABLE_COLLIDER"));
        }

        [Test]
        public void ValidateEntity2D_AutoDiscoveredDegeneratePolygon_AndExplicitOutsideRoot_AreReported()
        {
            var root = CreateGo("Root");
            var rb = root.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.simulated = true;

            var polyGo = CreateGo("BadPoly", root.transform);
            var poly = polyGo.AddComponent<PolygonCollider2D>();
            poly.SetPath(0, new[] { Vector2.zero, new Vector2(1f, 0f), new Vector2(2f, 0f) }); // Collinear zero area.

            var outsider = CreateGo("Outsider");
            var outsiderBox = outsider.AddComponent<BoxCollider2D>();
            outsiderBox.size = Vector2.one;

            var issues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(outsider.transform, outsiderBox, purpose: "ExternalHurtbox")
                }
            });

            Assert.That(issues.Select(i => i.Code), Contains.Item("COLLIDER_OUTSIDE_ROOT"));
            Assert.That(issues.Select(i => i.Code), Contains.Item("COLLIDER_ZERO_SIZE"));
            Assert.That(issues.Select(i => i.Code), Contains.Item("ENTITY_NO_REACHABLE_COLLIDER"));
        }

        [Test]
        public void ValidateEntity2D_DisabledByDefaultTriggerOnly_DoesNotSatisfyRequireAtLeastOneReachableCollider()
        {
            var root = CreateGo("TriggerOnly");
            var rb = root.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.simulated = true;

            var trigGo = CreateGo("AttackTrigger", root.transform);
            var trigBox = trigGo.AddComponent<BoxCollider2D>();
            trigBox.isTrigger = true;
            trigBox.enabled = false;
            trigBox.size = Vector2.one;

            var issues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(trigGo.transform, trigBox, disabledByDefault: true, requireTrigger: true, purpose: "AttackTrigger")
                }
            });

            Assert.That(issues.Select(i => i.Code), Is.EqualTo(new[] { "ENTITY_NO_REACHABLE_COLLIDER" }));
        }

        [Test]
        public void IsActiveRelativeToRoot_HandlesActiveInactiveAndOutsideNodes()
        {
            var root = CreateGo("Root");
            var mid = CreateGo("Mid", root.transform);
            var leaf = CreateGo("Leaf", mid.transform);
            var outside = CreateGo("Outside");

            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(null, root.transform), Is.False);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(leaf.transform, root.transform), Is.True);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(outside.transform, root.transform), Is.False);

            mid.SetActive(false);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(leaf.transform, root.transform), Is.False);

            mid.SetActive(true);
            root.SetActive(false);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(leaf.transform, root.transform), Is.False);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(leaf.transform, root.transform, requireRootActive: false), Is.True);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(root.transform, root.transform, requireRootActive: false), Is.True);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(outside.transform, root.transform, requireRootActive: false), Is.False);

            mid.SetActive(false);
            Assert.That(EntityPhysics2DValidator.IsActiveRelativeToRoot(leaf.transform, root.transform, requireRootActive: false), Is.False);
        }

        [Test]
        public void ValidateEntity2D_InactivePrefabRoot_ValidatesDescendantsWhenAllowed_AndStillCatchesInactiveChildrenAndRuntimeInactiveRoot()
        {
            var root = CreateGo("PooledPrefabRoot");
            var rb = root.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.simulated = true;
            var rootBox = root.AddComponent<BoxCollider2D>();
            rootBox.size = new Vector2(1f, 2f);

            var core = CreateGo("Core", root.transform);
            var combat = CreateGo("Combat", core.transform);
            root.SetActive(false);

            var explicitHurtbox = new[]
            {
                new MultiPartColliderDescriptor(
                    combat.transform,
                    collider: null,
                    createdAtRuntime: true,
                    disabledByDefault: false,
                    hasValidAuthoredSize: true,
                    purpose: "DamageReceiver")
            };

            // 1. Default AllowInactivePrefabRoot=true on prefab asset passes when root RB is simulated and descendants are active.
            var allowedIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                IsRuntimeInstance = false,
                Colliders = explicitHurtbox
            });
            Assert.That(allowedIssues, Is.Empty);

            // 2. Degenerate collider on an inactive prefab root is still validated rather than silently skipped.
            var badRootPoly = root.AddComponent<PolygonCollider2D>();
            badRootPoly.SetPath(0, new[] { Vector2.zero, new Vector2(1f, 0f), new Vector2(2f, 0f) });
            var badRootBoxIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                IsRuntimeInstance = false,
                Colliders = explicitHurtbox
            });
            Assert.That(badRootBoxIssues.Select(i => i.Code), Contains.Item("COLLIDER_ZERO_SIZE"));
            Object.DestroyImmediate(badRootPoly);

            // 3. Inactive descendant below inactive prefab root is STILL caught with COLLIDER_INACTIVE_IN_HIERARCHY.
            core.SetActive(false);
            var inactiveChildIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                IsRuntimeInstance = false,
                Colliders = explicitHurtbox
            });
            Assert.That(inactiveChildIssues.Select(i => i.Code), Contains.Item("COLLIDER_INACTIVE_IN_HIERARCHY"));
            core.SetActive(true);

            // 4. Opting out via AllowInactivePrefabRoot=false enforces strict root-active prefab semantics.
            var strictIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                AllowInactivePrefabRoot = false,
                IsRuntimeInstance = false,
                Colliders = explicitHurtbox
            });
            Assert.That(strictIssues.Select(i => i.Code), Contains.Item("COLLIDER_INACTIVE_IN_HIERARCHY"));
            Assert.That(strictIssues.Select(i => i.Code), Contains.Item("ENTITY_NO_REACHABLE_COLLIDER"));

            // 5. Runtime instances ALWAYS enforce activeInHierarchy regardless of AllowInactivePrefabRoot.
            var runtimeIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                IncludeAutoDiscoveredColliders = true,
                AllowInactivePrefabRoot = true,
                IsRuntimeInstance = true,
                Colliders = explicitHurtbox
            });
            Assert.That(runtimeIssues.Select(i => i.Code), Contains.Item("COLLIDER_INACTIVE_IN_HIERARCHY"));
            Assert.That(runtimeIssues.Select(i => i.Code), Contains.Item("ENTITY_NO_REACHABLE_COLLIDER"));
        }

        [Test]
        public void DiscoverAdapters_FindsPublicAdapter_AndSkipsExcludedAttribute()
        {
            var adapters = Physics2DPrefabAuditRunner.DiscoverAdapters(out var errors);
            Assert.That(errors, Is.Empty);
            Assert.That(adapters.Select(a => a.AdapterId), Contains.Item("zeroengine.tests.noop_probe"));
            Assert.That(adapters.Select(a => a.AdapterId), Does.Not.Contain("zeroengine.tests.excluded_probe"));
        }

        [Test]
        public void AuditRunner_AutoDiscoveryAndExplicitAdapters_ReadAdapterIdOnlyOncePerAudit()
        {
            var root = CreateGo("ProbeRoot");
            var rb = root.AddComponent<Rigidbody2D>();
            rb.bodyType = RigidbodyType2D.Kinematic;
            rb.simulated = true;
            var box = root.AddComponent<BoxCollider2D>();
            box.size = Vector2.one;

            // Auto-discovery path (adapters == null) must read AdapterId exactly once per discovered adapter.
            var autoReport = Physics2DPrefabAuditRunner.ValidatePrefab(root, "Assets/Test/ProbeRoot.prefab", adapters: null);
            Assert.That(autoReport.HasErrors, Is.False);
            Assert.That(autoReport.DiscoveredAdapterIds, Contains.Item("zeroengine.tests.noop_probe"));
            Assert.That(NoOpDiscoveryProbeAdapter.LastInstanceAdapterIdReadCount, Is.EqualTo(1));

            // Explicit adapter path across multiple prefabs must also read AdapterId only once for the entire audit.
            var singleReadAdapter = new SingleReadIdAdapter();
            var explicitReport = Physics2DPrefabAuditRunner.ValidatePrefabPaths(
                new[] { "Assets/Test/A.prefab", "Assets/Test/B.prefab" },
                _ => root,
                new IPrefabPhysics2DValidationAdapter[] { singleReadAdapter });
            Assert.That(explicitReport.HasErrors, Is.False);
            Assert.That(explicitReport.MatchedEntityCount, Is.EqualTo(2));
            Assert.That(singleReadAdapter.ReadCount, Is.EqualTo(1));
        }

        [Test]
        public void InstantiateAdapters_IsolatesConstructorAndGetterExceptions_AndSortsDeterministically()
        {
            var types = new[]
            {
                typeof(DeterministicOrderBAdapter),
                typeof(ThrowingCtorAdapter),
                typeof(ThrowingIdGetterAdapter),
                typeof(DeterministicOrderAAdapter),
                typeof(TieIdSecondAdapter),
                typeof(TieIdFirstAdapter),
            };

            var adapters = Physics2DPrefabAuditRunner.InstantiateAdapters(types, respectExcludeAttribute: false, out var errors);

            Assert.That(errors.Count, Is.EqualTo(2));
            Assert.That(errors.SelectMany(e => e.Issues).Select(i => i.Code),
                Is.EquivalentTo(new[] { "ADAPTER_ACTIVATION_FAILED", "ADAPTER_EXCEPTION" }));

            var orderedTypes = adapters.Select(a => a.GetType()).ToArray();
            Assert.That(orderedTypes, Is.EqualTo(new[]
            {
                typeof(DeterministicOrderAAdapter),
                typeof(DeterministicOrderBAdapter),
                typeof(TieIdFirstAdapter),
                typeof(TieIdSecondAdapter),
            }));
        }

        [Test]
        public void AuditRunner_ValidatePrefab_RunsBothEntityAndMultiPart_AndIsolatesAdapterExceptionsAndBadIdGetter()
        {
            var root = CreateGo("BossRoot");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = true;

            var body = CreateGo("Body", root.transform);
            var bodyBox = body.AddComponent<BoxCollider2D>();
            bodyBox.isTrigger = true;
            bodyBox.size = new Vector2(2f, 2f);

            var roster = CreateAsset<MultiPartRosterConfig>();
            roster.Configure("test_boss", 0.5f, 0.7f, new[]
            {
                new PartSlotConfig { SlotId = "body", GroupId = "core", Role = PartRole.Core }
            }, Array.Empty<PartInterruptRuleConfig>());

            var goodAdapter = new DelegateAdapter(
                "test.good",
                (go, _) => new EntityPhysics2DValidationRequest
                {
                    Root = go,
                    RequireRootRigidbody2D = true,
                    RequireSimulatedRootBody = true,
                    RequireAtLeastOneReachableCollider = true
                },
                (go, _) => new MultiPartRigValidationRequest
                {
                    Root = go,
                    Roster = roster,
                    PartBindings = new[]
                    {
                        new MultiPartRigSlotBinding("body", body.transform, PartPhysicsCapability.Damageable)
                    }
                });

            var cleanReport = Physics2DPrefabAuditRunner.ValidatePrefab(root, "Assets/Test/BossRoot.prefab", new[] { goodAdapter });
            Assert.That(cleanReport.HasErrors, Is.False);
            Assert.That(cleanReport.ScannedPrefabCount, Is.EqualTo(1));
            Assert.That(cleanReport.MatchedPrefabCount, Is.EqualTo(1));
            Assert.That(cleanReport.MatchedEntityCount, Is.EqualTo(1));
            Assert.That(cleanReport.MatchedMultiPartRigCount, Is.EqualTo(1));
            Assert.That(cleanReport.Entries, Is.Empty);

            var throwingAdapter = new ThrowingAdapter();
            var throwingIdAdapter = new ThrowingIdGetterAdapter();
            var mixedReport = Physics2DPrefabAuditRunner.ValidatePrefab(
                root,
                "Assets/Test/BossRoot.prefab",
                new IPrefabPhysics2DValidationAdapter[] { throwingIdAdapter, throwingAdapter, goodAdapter });

            Assert.That(mixedReport.HasErrors, Is.True);
            Assert.That(mixedReport.ErrorCount, Is.EqualTo(3));
            Assert.That(mixedReport.MatchedEntityCount, Is.EqualTo(1), "Good adapter must still execute after throwing getter and throwing builder adapters.");
            Assert.That(mixedReport.MatchedMultiPartRigCount, Is.EqualTo(1));
            Assert.That(mixedReport.Entries.All(e => e.Issues.Any(i => i.Code == "ADAPTER_EXCEPTION")), Is.True);
            Assert.That(mixedReport.DiscoveredAdapterIds, Is.EqualTo(new[] { "test.throwing", "test.good" }));
        }

        [Test]
        public void AuditRunner_ValidateProjectPrefabs_ScansFolderAndCatchesBrokenPrefabCorruptPrefabAndInvalidFolders()
        {
            string tempFolderName = "TempPhysics2DAudit_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string tempFolderPath = "Assets/" + tempFolderName;
            string folderGuid = AssetDatabase.CreateFolder("Assets", tempFolderName);
            Assert.That(string.IsNullOrEmpty(folderGuid), Is.False);

            try
            {
                var goodGo = CreateGo("GoodEntity");
                var goodRb = goodGo.AddComponent<Rigidbody2D>();
                goodRb.bodyType = RigidbodyType2D.Kinematic;
                goodRb.simulated = true;
                var goodBox = goodGo.AddComponent<BoxCollider2D>();
                goodBox.size = Vector2.one;
                string goodPath = $"{tempFolderPath}/GoodEntity.prefab";
                PrefabUtility.SaveAsPrefabAsset(goodGo, goodPath);

                var badGo = CreateGo("BadEntity");
                var badRb = badGo.AddComponent<Rigidbody2D>();
                badRb.bodyType = RigidbodyType2D.Kinematic;
                badRb.simulated = false;
                var badBox = badGo.AddComponent<BoxCollider2D>();
                badBox.size = Vector2.one;
                string badPath = $"{tempFolderPath}/BadEntity.prefab";
                PrefabUtility.SaveAsPrefabAsset(badGo, badPath);

                var adapter = new DelegateAdapter(
                    "test.disk",
                    (go, _) => new EntityPhysics2DValidationRequest
                    {
                        Root = go,
                        RequireRootRigidbody2D = true,
                        RequireSimulatedRootBody = true,
                        RequireAtLeastOneReachableCollider = true
                    },
                    null);

                var report = Physics2DPrefabAuditRunner.ValidateProjectPrefabs(
                    searchFolders: new[] { tempFolderPath },
                    adapters: new[] { adapter });

                Assert.That(report.ScannedPrefabCount, Is.EqualTo(2));
                Assert.That(report.MatchedPrefabCount, Is.EqualTo(2));
                Assert.That(report.MatchedEntityCount, Is.EqualTo(2));
                Assert.That(report.HasErrors, Is.True);
                Assert.That(report.Entries.Count, Is.EqualTo(1));
                Assert.That(report.Entries[0].AssetPath, Is.EqualTo(badPath));
                Assert.That(report.Entries[0].Issues.Select(i => i.Code), Contains.Item("ENTITY_ROOT_RB2D_UNSIMULATED"));
                Assert.That(report.FormatSummary(), Does.Contain("BadEntity.prefab"));

                // Whitespace/blank searchFolders must fail closed with SEARCH_FOLDER_NOT_FOUND rather than returning 0 errors.
                var blankFoldersReport = Physics2DPrefabAuditRunner.ValidateProjectPrefabs(
                    searchFolders: new[] { "   ", "" },
                    adapters: new[] { adapter });
                Assert.That(blankFoldersReport.HasErrors, Is.True);
                Assert.That(blankFoldersReport.ErrorCount, Is.EqualTo(2));
                Assert.That(blankFoldersReport.Entries.All(e => e.Issues.Any(i => i.Code == "SEARCH_FOLDER_NOT_FOUND")), Is.True);

                var missingFolderReport = Physics2DPrefabAuditRunner.ValidateProjectPrefabs(
                    searchFolders: new[] { "Assets/DoesNotExist_" + Guid.NewGuid().ToString("N") },
                    adapters: new[] { adapter });
                Assert.That(missingFolderReport.HasErrors, Is.True);
                Assert.That(missingFolderReport.Entries[0].Issues.Select(i => i.Code), Contains.Item("SEARCH_FOLDER_NOT_FOUND"));

                // Null prefab load result must fail closed with PREFAB_LOAD_FAILED.
                var loadFailReport = Physics2DPrefabAuditRunner.ValidatePrefabPaths(
                    new[] { $"{tempFolderPath}/MissingOrCorrupt.prefab" },
                    _ => null,
                    new[] { adapter });
                Assert.That(loadFailReport.HasErrors, Is.True);
                Assert.That(loadFailReport.ScannedPrefabCount, Is.EqualTo(0));
                Assert.That(loadFailReport.Entries.SelectMany(e => e.Issues).Select(i => i.Code), Contains.Item("PREFAB_LOAD_FAILED"));
            }
            finally
            {
                AssetDatabase.DeleteAsset(tempFolderPath);
            }
        }

        [Test]
        public void ValidateEntity2D_PresenceColliderAndCoaxialNodes_EnforceUnifiedEntityContract()
        {
            var root = CreateGo("BossEntity");
            var rootRb = root.AddComponent<Rigidbody2D>();
            rootRb.bodyType = RigidbodyType2D.Kinematic;
            rootRb.simulated = true;
            var rootBox = root.AddComponent<BoxCollider2D>();
            rootBox.size = new Vector2(4f, 4f);
            rootBox.enabled = false; // Historical ZOS-1422 defect: presence collider disabled on prefab!

            var core = CreateGo("Core", root.transform);
            core.transform.localPosition = new Vector3(0f, -45.5f, 0f); // Historical ZOS-1422 defect: Core split from Root!
            var combat = CreateGo("Combat", core.transform);
            var combatBox = combat.AddComponent<BoxCollider2D>();
            combatBox.size = new Vector2(4f, 4f);
            combatBox.isTrigger = true;

            var brokenIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                PresenceCollider = new MultiPartColliderDescriptor(
                    root.transform,
                    rootBox,
                    createdAtRuntime: false,
                    disabledByDefault: true, // Validator must force PresenceCollider DisabledByDefault=false.
                    hasValidAuthoredSize: true,
                    purpose: "CollisionSensesPresence"),
                RequiredCoaxialNodes = new[] { core.transform },
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(combat.transform, combatBox, purpose: "DamageReceiver")
                }
            });

            Assert.That(brokenIssues.Exists(i => i.Code == "COLLIDER_DISABLED"), Is.True,
                "Disabled PresenceCollider must fail closed even when DamageReceiver is valid and reachable.");
            Assert.That(brokenIssues.Exists(i => i.Code == "ENTITY_COAXIAL_OFFSET"), Is.True,
                "XY-offset Core node must fail ENTITY_COAXIAL_OFFSET.");

            // Fixing presence collider + aligning Core XY to (0,0) (Z-only offset is allowed in 2D) passes cleanly.
            rootBox.enabled = true;
            core.transform.localPosition = new Vector3(0f, 0f, -3.5f);

            var cleanIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                RequireAtLeastOneReachableCollider = true,
                PresenceCollider = new MultiPartColliderDescriptor(
                    root.transform,
                    rootBox,
                    createdAtRuntime: false,
                    disabledByDefault: false,
                    hasValidAuthoredSize: true,
                    purpose: "CollisionSensesPresence"),
                RequiredCoaxialNodes = new[] { core.transform },
                Colliders = new[]
                {
                    new MultiPartColliderDescriptor(combat.transform, combatBox, purpose: "DamageReceiver")
                }
            });

            Assert.That(cleanIssues, Is.Empty);

            // Detaching presence collider onto a separate sub-Rigidbody2D must fail PRESENCE_COLLIDER_BODY_MISMATCH.
            var childHost = CreateGo("DetachedBody", root.transform);
            var childRb = childHost.AddComponent<Rigidbody2D>();
            childRb.bodyType = RigidbodyType2D.Kinematic;
            childRb.simulated = true;
            var childPresence = childHost.AddComponent<BoxCollider2D>();
            childPresence.size = new Vector2(4f, 4f);

            var outsider = CreateGo("ExternalCore");
            var mismatchIssues = EntityPhysics2DValidator.ValidateEntity2D(new EntityPhysics2DValidationRequest
            {
                Root = root,
                RequireRootRigidbody2D = true,
                RequireSimulatedRootBody = true,
                PresenceCollider = new MultiPartColliderDescriptor(
                    childHost.transform,
                    childPresence,
                    purpose: "CollisionSensesPresence"),
                RequiredCoaxialNodes = new[] { outsider.transform }
            });

            Assert.That(mismatchIssues.Exists(i => i.Code == "PRESENCE_COLLIDER_BODY_MISMATCH"), Is.True);
            Assert.That(mismatchIssues.Exists(i => i.Code == "COAXIAL_NODE_OUTSIDE_ROOT"), Is.True);
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class DelegateAdapter : IPrefabPhysics2DValidationAdapter
        {
            private readonly Func<GameObject, string, EntityPhysics2DValidationRequest> entityBuilder;
            private readonly Func<GameObject, string, MultiPartRigValidationRequest> rigBuilder;

            public string AdapterId { get; }

            public DelegateAdapter(
                string id,
                Func<GameObject, string, EntityPhysics2DValidationRequest> entityBuilder,
                Func<GameObject, string, MultiPartRigValidationRequest> rigBuilder)
            {
                AdapterId = id;
                this.entityBuilder = entityBuilder;
                this.rigBuilder = rigBuilder;
            }

            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request)
            {
                request = entityBuilder != null ? entityBuilder(prefabRoot, assetPath) : null;
                return request != null;
            }

            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request)
            {
                request = rigBuilder != null ? rigBuilder(prefabRoot, assetPath) : null;
                return request != null;
            }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class ThrowingAdapter : IPrefabPhysics2DValidationAdapter
        {
            public string AdapterId => "test.throwing";

            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request)
                => throw new InvalidOperationException("boom-entity");

            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request)
                => throw new InvalidOperationException("boom-rig");
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class ThrowingIdGetterAdapter : IPrefabPhysics2DValidationAdapter
        {
            public string AdapterId => throw new InvalidOperationException("boom-id");

            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request)
            {
                request = null;
                return false;
            }

            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request)
            {
                request = null;
                return false;
            }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class ThrowingCtorAdapter : IPrefabPhysics2DValidationAdapter
        {
            public ThrowingCtorAdapter() => throw new InvalidOperationException("boom-ctor");
            public string AdapterId => "test.throwing_ctor";
            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request) { request = null; return false; }
            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request) { request = null; return false; }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class DeterministicOrderAAdapter : IPrefabPhysics2DValidationAdapter
        {
            public string AdapterId => "  alpha  ";
            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request) { request = null; return false; }
            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request) { request = null; return false; }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class DeterministicOrderBAdapter : IPrefabPhysics2DValidationAdapter
        {
            public string AdapterId => "beta";
            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request) { request = null; return false; }
            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request) { request = null; return false; }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class TieIdFirstAdapter : IPrefabPhysics2DValidationAdapter
        {
            public string AdapterId => "shared.id";
            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request) { request = null; return false; }
            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request) { request = null; return false; }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class TieIdSecondAdapter : IPrefabPhysics2DValidationAdapter
        {
            public string AdapterId => "shared.id";
            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request) { request = null; return false; }
            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request) { request = null; return false; }
        }

        [ExcludeFromPrefabPhysics2DAudit]
        private sealed class SingleReadIdAdapter : IPrefabPhysics2DValidationAdapter
        {
            public int ReadCount { get; private set; }

            public string AdapterId
            {
                get
                {
                    ReadCount++;
                    if (ReadCount > 1)
                        throw new InvalidOperationException("AdapterId must not be read more than once per audit.");
                    return "test.single_read";
                }
            }

            public bool TryBuildEntity2DRequest(GameObject prefabRoot, string assetPath, out EntityPhysics2DValidationRequest request)
            {
                request = new EntityPhysics2DValidationRequest
                {
                    Root = prefabRoot,
                    RequireRootRigidbody2D = true,
                    RequireSimulatedRootBody = true,
                    RequireAtLeastOneReachableCollider = true
                };
                return true;
            }

            public bool TryBuildMultiPartRigRequest(GameObject prefabRoot, string assetPath, out MultiPartRigValidationRequest request)
            {
                request = null;
                return false;
            }
        }
    }
}
