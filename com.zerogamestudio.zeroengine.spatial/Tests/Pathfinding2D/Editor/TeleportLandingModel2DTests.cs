using System;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools.Constraints;
using UnityEngine.Tilemaps;
using Is = NUnit.Framework.Is;
using AllocIs = UnityEngine.TestTools.Constraints.Is;
using Object = UnityEngine.Object;

namespace ZeroEngine.Pathfinding2D.Tests.Editor
{
    [TestFixture]
    [Category("ZeroEngine.Pathfinding2D.TeleportLanding")]
    public sealed class TeleportLandingModel2DTests
    {
        [TestCase(0d)]
        [TestCase(.375d)]
        public void AxisSections_PreserveRoundedCapsAndOrientation(double radius)
        {
            var points = new[] { new Vec2D(0, 0), new Vec2D(3, 0), new Vec2D(0, 2) };
            var k = new ConvexPrimitive2D { VertexCount = 3, Radius = radius,
                Aabb = TeleportCspaceGeometry2D.ComputeAabb(points, 0, 3, radius) };
            Assert.True(TeleportCspaceGeometry2D.TryIntersectHorizontalLine(k, points, 1, out var left, out var right));
            Assert.True(TeleportCspaceGeometry2D.TryIntersectVerticalLine(k, points, 1.5, out var bottom, out var top));
            Assert.AreEqual(-radius, left, 1e-9);
            Assert.AreEqual(-radius, bottom, 1e-9);
            Assert.AreEqual(1.5 + Math.Sqrt(13) * radius / 2, right, 1e-9);
            Assert.AreEqual(1 + Math.Sqrt(13) * radius / 3, top, 1e-9);
        }

        private const int SolidLayer = 0;
        private const int AirLayer = 1;
        private const int DynamicBlockerLayer = 2;
        private const int ActorLayer = 4;
        private static readonly LayerMask SolidLayerMask = 1 << SolidLayer;
        private static readonly LayerMask AirLayerMask = 1 << AirLayer;
        private static readonly LayerMask DynamicBlockerLayerMask = 1 << DynamicBlockerLayer;

        private static readonly Vector2 TestOrigin = new(9000f, 9000f);
        private readonly List<GameObject> createdObjects = new();
        private readonly List<Object> createdAssets = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = 0; i < createdObjects.Count; i++)
                if (createdObjects[i]) Object.DestroyImmediate(createdObjects[i]);
            createdObjects.Clear();

            for (int i = 0; i < createdAssets.Count; i++)
                if (createdAssets[i]) Object.DestroyImmediate(createdAssets[i]);
            createdAssets.Clear();
        }

        [Test]
        public void SymmetricReachability_SteppedTerrace_MatchesUpwardAndDownward()
        {
            BuildThreeStepCompositeTerrace(TestOrigin, CompositeCollider2D.GeometryType.Polygons);
            var body = CreatePlayerBody(TestOrigin + new Vector2(34f, 2.30f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            Vector2[] points =
            {
                TestOrigin + new Vector2(24.5f, 0.32f),  // lower terrace open
                TestOrigin + new Vector2(27.50f, 0.32f), // lower terrace hugging step wall x=28
                TestOrigin + new Vector2(30.0f, 2.30f),  // middle terrace near edge
                TestOrigin + new Vector2(34.0f, 2.30f),  // middle terrace center
                TestOrigin + new Vector2(34.0f, 2.50f),  // middle terrace airborne
                TestOrigin + new Vector2(39.45f, 2.32f), // middle terrace hugging upper wall x=40
                TestOrigin + new Vector2(45.0f, 4.30f),  // upper terrace
            };

            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            for (int i = 0; i < points.Length; i++)
            {
                for (int j = 0; j < points.Length; j++)
                {
                    bool ab = TeleportLandingModel2D.IsSymmetricMonotoneReachable(body.transform, body, points[i], points[j], solid, air);
                    bool ba = TeleportLandingModel2D.IsSymmetricMonotoneReachable(body.transform, body, points[j], points[i], solid, air);
                    Assert.That(ab, Is.EqualTo(ba), $"Asymmetry between point {i} ({points[i]}) and point {j} ({points[j]}).");
                    Assert.That(ab, Is.True, $"Expected stepped terrace reachability between {i} and {j}.");
                }
            }
        }

        [Test]
        public void SymmetricReachability_BlockedArchitectures_RejectInBothDirections()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // 1. Separating continuous horizontal floor
            {
                Vector2 o = TestOrigin + new Vector2(0f, 100f);
                CreateBox("FloorSep", "Solid", o, new Vector2(30f, 0.5f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 3f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-4f, 3f), o + new Vector2(4f, -3f), solid, air, expected: false, "Separating floor");
            }

            // 2. C-shaped overhanging shelf under upper terrace (air gap between upper ledge and lower shelf)
            {
                Vector2 o = TestOrigin + new Vector2(0f, 200f);
                CreateBox("UpperLedge", "Solid", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f));
                CreateBox("BackWall", "Solid", o + new Vector2(-7f, -2f), new Vector2(0.6f, 4.6f));
                CreateBox("UnderShelf", "Solid", o + new Vector2(-2f, -2.2f), new Vector2(10f, 0.4f));
                CreateBox("BottomFloor", "Solid", o + new Vector2(0f, -4.5f), new Vector2(20f, 0.6f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(0f, -3.53f), solid, air, expected: false, "C-overhang shelf");
            }

            // 3. Independent diagonal short barrier in drop path
            {
                Vector2 o = TestOrigin + new Vector2(0f, 300f);
                CreateBox("UpperLedge", "Solid", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f));
                CreateBox("DiagBarrier", "Solid", o + new Vector2(0.8f, -2.0f), new Vector2(0.5f, 1.8f));
                CreateBox("LowerGround", "Solid", o + new Vector2(4f, -3.5f), new Vector2(20f, 0.6f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(3.4f, -2.53f), solid, air, expected: false, "Diagonal barrier");
            }

            // 4. Zero-headroom pinch (ceiling touching top of upper terrace at y = H.Y) vs passable tight headroom (+0.05u)
            {
                Vector2 o = TestOrigin + new Vector2(0f, 400f);
                CreateBox("UpperLedge", "Solid", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f)); // top = 0.3
                // Body halfY = 0.65 -> H.Y = 0.95. Ceiling bottom at 0.3 + 1.30 = 1.60 -> zero headroom!
                var ceil = CreateBox("ZeroHeadroomCeiling", "Solid", o + new Vector2(0f, 2.1f), new Vector2(6f, 1.0f)); // bottom = 1.60, x in [-3, +3]
                CreateBox("LowerGround", "Solid", o + new Vector2(4f, -3.5f), new Vector2(20f, 0.6f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(3.4f, -2.53f), solid, air, expected: false, "Zero-headroom pinch");

                // Raising the ceiling by +0.05u opens a genuine tight corridor -> symmetrically reachable!
                ceil.transform.position = o + new Vector2(0f, 2.15f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(3.4f, -2.53f), solid, air, expected: true, "Tight passable headroom (+0.05u)");
            }

            // 5. Partial-height vertical wall (does not span full bandMinY..bandMaxY)
            {
                Vector2 o = TestOrigin + new Vector2(0f, 500f);
                CreateBox("ShortWall", "Solid", o + new Vector2(0f, 0f), new Vector2(0.5f, 1.0f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: false, "Partial-height wall");
            }

            // 6. Full-height static vertical wall (allowed symmetrically both ways)
            {
                Vector2 o = TestOrigin + new Vector2(0f, 600f);
                CreateBox("FullWall", "Solid", o + new Vector2(0f, 0f), new Vector2(0.5f, 20f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Full-height wall");
            }

            // 7. AirPlatform ledge (moving/special layer) is NOT exempted as static stepped terrain
            {
                Vector2 o = TestOrigin + new Vector2(0f, 700f);
                CreateBox("AirLedge", "Air", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f));
                CreateBox("LowerGround", "Solid", o + new Vector2(4f, -3.5f), new Vector2(20f, 0.6f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(3.4f, -2.53f), solid, air, expected: false, "AirPlatform ledge");
            }
        }

        [Test]
        public void FlushSeparateBoxStaircase_MatchesCompositeBehaviorSymmetrically()
        {
            Vector2 o = TestOrigin + new Vector2(200f, 0f);
            // Two separate touching BoxCollider2Ds forming an identical step at x=28 (top -1 -> +1).
            CreateBox("LowerBox", "Solid", o + new Vector2(20f, -3.5f), new Vector2(40f, 5f)); // x in [0, 40], top = -1
            CreateBox("UpperStepBox", "Solid", o + new Vector2(34f, 0f), new Vector2(12f, 2f)); // x in [28, 40], y in [-1, +1]
            var body = CreatePlayerBody(o + new Vector2(34f, 2.30f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            Vector2 high = o + new Vector2(34f, 2.30f);
            Vector2 low = o + new Vector2(27.50f, 0.32f);
            AssertSymmetricResult(body, high, low, SolidLayerMask, AirLayerMask,
                expected: true, "Flush box staircase");
        }

        [Test]
        public void StartPenetrationRecovery_RecoversShallowFloorContactAndRejectsDeepOrCeilingOrSidePenetration()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Shallow floor skin overlap (-0.015u) -> recovered cleanly.
            {
                Vector2 o = TestOrigin + new Vector2(400f, 0f);
                CreateBox("Floor", "Solid", o + new Vector2(0f, -1f), new Vector2(20f, 2f)); // top = 0
                var body = CreatePlayerBody(o + new Vector2(-3f, 1.30f - 0.015f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(2f, 1.32f), Vector2.zero, o.y + 100f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
                Assert.That(ok, Is.True, $"Shallow floor contact should recover, got {res.Failure}");
            }

            // Deep floor embed (-0.15u) -> rejected!
            {
                Vector2 o = TestOrigin + new Vector2(400f, 100f);
                CreateBox("Floor", "Solid", o + new Vector2(0f, -1f), new Vector2(20f, 2f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 1.30f - 0.15f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(2f, 1.32f), Vector2.zero, o.y + 100f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
                Assert.That(ok, Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
            }

            // Shallow ceiling underside overlap (-0.008u) -> rejected!
            {
                Vector2 o = TestOrigin + new Vector2(400f, 200f);
                CreateBox("Ceiling", "Solid", o + new Vector2(0f, 2f), new Vector2(20f, 2f)); // bottom = 1
                var body = CreatePlayerBody(o + new Vector2(-3f, 1f - 1.30f + 0.008f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(2f, -1f), Vector2.zero, o.y + 100f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
                Assert.That(ok, Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
            }

            // Shallow side wall overlap (-0.01u) -> rejected!
            {
                Vector2 o = TestOrigin + new Vector2(400f, 300f);
                CreateBox("SideWall", "Solid", o + new Vector2(-4f, 0f), new Vector2(1f, 10f)); // right = -3.5
                var body = CreatePlayerBody(o + new Vector2(-3.5f + 0.45f - 0.01f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(2f, 0f), Vector2.zero, o.y + 100f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
                Assert.That(ok, Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
            }
        }

        [Test]
        public void FixedAttackIntent_DoesNotBypassInterveningShelfByShiftingLandingFarAway()
        {
            Vector2 o = TestOrigin + new Vector2(600f, 0f);
            // Upper ledge at x in [-7, -1], shelf directly above target at x in [1, 7], lower floor below.
            CreateBox("UpperLedge", "Solid", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f));
            CreateBox("ShelfAboveTarget", "Solid", o + new Vector2(4f, -1.6f), new Vector2(4f, 0.4f));
            CreateBox("LowerGround", "Solid", o + new Vector2(4f, -3.5f), new Vector2(20f, 0.6f));
            var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
            Physics2D.SyncTransforms();

            // Target is at x=4 under the shelf; within maximumDistance=9.6 there IS open floor at x=0 or x=8,
            // but fixed structural landing Q is right beside target under the shelf -> MUST REJECT!
            var query = MakeQuery(o + new Vector2(4f, -2.8f), new Vector2(-0.6f, 0f), o.y + 10f,
                SolidLayerMask, AirLayerMask);
            bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
            Assert.That(ok, Is.False, $"Fixed attack intent should reject shelf-blocked target instead of shifting to {res.RootPosition}");
            Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.IntentBlocked));
        }

        [Test]
        public void NonTerrainCollidableActorAtQ_DisplacesWithinSameStructuralSpace()
        {
            Vector2 o = TestOrigin + new Vector2(800f, 0f);
            CreateBox("Ground", "Solid", o + new Vector2(0f, -1f), new Vector2(24f, 2f)); // top = 0
            // Place a collidable NPC right on top of preferred landing (target + (1, 0) = (1, 1.32)).
            var blocker = CreateBox("BlockingNpc", "DynamicBlocker", o + new Vector2(1f, 1.32f), new Vector2(1.2f, 2.4f));
            // Use Platform layer on body so NPC is collidable, or test with blockingMask=Platform|NPC and ignoredLayers=0.
            var body = CreatePlayerBody(o + new Vector2(-5f, 1.32f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            LayerMask blocking = SolidLayerMask | DynamicBlockerLayerMask;
            var query = new TeleportLandingQuery2D(
                targetPosition: o + new Vector2(0f, 0.5f),
                preferredOffset: new Vector2(1f, 0f),
                maximumDistance: 9.6f,
                clearance: 0.02f,
                highestCentreY: o.y + 2.0f,
                blockingMask: blocking,
                solidTerrainMask: SolidLayerMask,
                nonExemptTerrainMask: AirLayerMask,
                triggerBlockingMask: SolidLayerMask,
                ignoredLayers: default,
                ignoredTargetRoot: null,
                boundary: null);

            bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
            Assert.That(ok, Is.True, $"Expected actor displacement around Q, got {res.Failure}");
            body.transform.position = res.RootPosition;
            Physics2D.SyncTransforms();
            Assert.That(body.Distance(blocker).isOverlapped, Is.False);
            Assert.That(res.RootPosition.x, Is.GreaterThanOrEqualTo(o.x - 0.01f));
        }

        [Test]
        public void CapsuleBody_ExactMinkowskiClearsWallWithoutFalseOverlap()
        {
            Vector2 o = TestOrigin + new Vector2(1000f, 0f);
            var wall = CreateBox("CapsuleWall", "Solid", o + new Vector2(1.2f, 0f), new Vector2(0.4f, 10f)); // x in [1.0, 1.4]
            var go = new GameObject("CapsulePlayer");
            go.layer = ResolveTestLayer("Actor");
            go.transform.position = o + new Vector2(-4f, 0f);
            createdObjects.Add(go);
            var capsule = go.AddComponent<CapsuleCollider2D>();
            capsule.size = new Vector2(0.9f, 2.2f);
            Physics2D.SyncTransforms();

            var query = MakeQuery(o, new Vector2(0.8f, 0f), o.y + 5f,
                SolidLayerMask, AirLayerMask);
            bool ok = TeleportLandingModel2D.TryResolve(go.transform, capsule, in query, out var res);
            Assert.That(ok, Is.True, $"Capsule should resolve beside wall, got {res.Failure}");
            go.transform.position = res.RootPosition;
            Physics2D.SyncTransforms();
            Assert.That(capsule.Distance(wall).isOverlapped, Is.False);
            Assert.That(res.RootPosition.x, Is.GreaterThanOrEqualTo(o.x - 0.01f));
        }

        [Test]
        public void InvalidInputs_FailClosedWithoutThrowing()
        {
            var body = CreatePlayerBody(TestOrigin + new Vector2(1200f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var nanQuery = MakeQuery(new Vector2(float.NaN, 0f), Vector2.right, 10f,
                SolidLayerMask, AirLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in nanQuery, out var res1), Is.False);
            Assert.That(res1.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidInput));

            var zeroMaskQuery = new TeleportLandingQuery2D(
                TestOrigin, Vector2.right, 9.6f, 0.02f, 10f,
                default, default, default, default, default, null, null);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in zeroMaskQuery, out var res2), Is.False);
            Assert.That(res2.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidInput));
        }

        [Test]
        public void WarmedUpQuery_AllocatesZeroManagedMemory()
        {
            Vector2 o = TestOrigin + new Vector2(1400f, 0f);
            BuildThreeStepCompositeTerrace(o, CompositeCollider2D.GeometryType.Polygons);
            var body = CreatePlayerBody(o + new Vector2(34f, 2.30f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var query = MakeQuery(o + new Vector2(26.8f, 0.0f), new Vector2(1f, 0f), o.y + 1.32f,
                SolidLayerMask, AirLayerMask);

            // Warmup to ensure static initialization and PhysicsShapeGroup2D capacity are primed.
            Vector3 startPos = body.transform.position;
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in query, out _), Is.True);
            Assert.That(TeleportLandingModel2D.TryResolveAndSet(body.transform, body, in query, out _), Is.True);
            body.transform.position = startPos;
            Physics2D.SyncTransforms();

            // Positive control: prove Unity's native GC allocation constraint actively detects managed allocations.
            Assert.That(() =>
            {
                var probe = new byte[256];
                System.GC.KeepAlive(probe);
            }, AllocIs.AllocatingGCMemory(),
                "Unity GC allocation constraint must actively detect managed allocations.");

            // Measure pure solver calls without NUnit constraint allocations inside the timed loop.
            bool allOk = true;
            var bodyTransform = body.transform;
            Assert.That(() =>
            {
                for (int i = 0; i < 10; i++)
                    allOk &= TeleportLandingModel2D.TryResolve(bodyTransform, body, in query, out _);
            }, AllocIs.Not.AllocatingGCMemory(),
                "Expected 0 managed bytes allocated across 10 TryResolve calls.");

            Assert.That(allOk, Is.True);

            // Also verify TryResolveAndSet (including live post-commit geometric clearance check) allocates 0 managed bytes.
            bool commitAllOk = true;
            Assert.That(() =>
            {
                for (int i = 0; i < 5; i++)
                {
                    bodyTransform.position = startPos;
                    commitAllOk &= TeleportLandingModel2D.TryResolveAndSet(bodyTransform, body, in query, out _);
                }
            }, AllocIs.Not.AllocatingGCMemory(),
                "Expected 0 managed bytes allocated across 5 TryResolveAndSet calls.");

            Assert.That(commitAllOk, Is.True);

            // Forced skin-overlap + active boundary check: place a static Box (edgeRadius=0) 0.002u away from a Solid circle
            // (< 0.005u Box2D polygon skin so Physics2D.Distance reports isOverlapped=true and forces HasLiveGeometricClearance
            // AND IsLiveBodyInsideBoundaryDouble to execute), asserting both exact execution count (5/5) and 0 managed bytes.
            Vector2 skinOrigin = o + new Vector2(120f, 0f);
            var skinObs = CreateCircle("GcSkinObs", "Solid", skinOrigin + new Vector2(0f, 0f), 0.5f);
            var skinBoundary = CreatePolygon("GcSkinBoundary", "Air", skinOrigin, new[]
            {
                new Vector2(-4f, -4f), new Vector2(4f, -4f), new Vector2(4f, 4f), new Vector2(-4f, 4f)
            });
            skinBoundary.enabled = false;
            var skinBody = CreatePlayerBody(skinOrigin + new Vector2(3f, 0f), new Vector2(1f, 1f), 0f);
            Physics2D.SyncTransforms();

            Vector3 skinStart = skinBody.transform.position;
            var skinQuery = new TeleportLandingQuery2D(
                targetPosition: skinOrigin + new Vector2(1.002f, 0f),
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 0.001f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                boundary: skinBoundary);

            // Warmup once and confirm Unity Physics2D actually triggers the skin-overlap / below-clearance branch.
            int warmupCallsBefore = TeleportLanding2D.LiveGeometricClearanceCallCount;
            Assert.That(TeleportLandingModel2D.TryResolveAndSet(skinBody.transform, skinBody, in skinQuery, out _), Is.True);
            var liveDist = Physics2D.Distance(skinBody, skinObs);
            Assert.That(liveDist.isValid, Is.True);
            Assert.That(liveDist.isOverlapped, Is.True,
                $"Expected strict Box2D polygon-skin isOverlapped=true at 0.002u gap, got isOverlapped={liveDist.isOverlapped}, dist={liveDist.distance:F6}");
            Assert.That(TeleportLanding2D.LiveGeometricClearanceCallCount - warmupCallsBefore, Is.EqualTo(1),
                "Warmup must execute HasLiveGeometricClearance exactly once.");
            skinBody.transform.position = skinStart;
            Physics2D.SyncTransforms();

            bool skinAllOk = true;
            var skinTransform = skinBody.transform;
            int skinCallsBefore = TeleportLanding2D.LiveGeometricClearanceCallCount;
            Assert.That(() =>
            {
                for (int i = 0; i < 5; i++)
                {
                    skinTransform.position = skinStart;
                    skinAllOk &= TeleportLandingModel2D.TryResolveAndSet(skinTransform, skinBody, in skinQuery, out _);
                }
            }, AllocIs.Not.AllocatingGCMemory(),
                "Expected 0 managed bytes in forced HasLiveGeometricClearance + IsLiveBodyInsideBoundaryDouble path.");
            int skinCallsExecuted = TeleportLanding2D.LiveGeometricClearanceCallCount - skinCallsBefore;
            Assert.That(skinAllOk, Is.True);
            Assert.That(skinCallsExecuted, Is.EqualTo(5),
                $"Expected HasLiveGeometricClearance to execute on all 5 measured iterations, got {skinCallsExecuted}.");
        }

        // =========================================================================
        // Astra Round 1 Counterexample Regressions (Findings 1–13)
        // =========================================================================

        [Test]
        public void Finding1_SlantedCeilingCrossingSearchBoxTop_BlocksPassageSymmetricallyAndUnderMirror()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            foreach (float mirror in new[] { 1f, -1f })
            {
                Vector2 o = TestOrigin + new Vector2(2000f, mirror > 0f ? 0f : 100f);
                // Ground [-3, 7.5] x [-4, 0]
                CreateBox("SlantedGround", "Solid", o + new Vector2(mirror * 2.25f, -2f), new Vector2(10.5f, 4f));
                // Slanted ceiling polygon (0,15.5), (7,1.5), (7,1.7), (0,15.7)
                CreatePolygon("SlantedCeiling", "Solid", o, new[]
                {
                    new Vector2(mirror * 0f, 15.5f),
                    new Vector2(mirror * 7f, 1.5f),
                    new Vector2(mirror * 7f, 1.7f),
                    new Vector2(mirror * 0f, 15.7f),
                });
                var body = CreatePlayerBody(o + new Vector2(mirror * -1f, 6f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                Vector2 h = o + new Vector2(mirror * -1f, 6f);
                Vector2 l = o + new Vector2(mirror * 8f, -1.8f);
                AssertSymmetricResult(body, h, l, solid, air, expected: false, $"Slanted ceiling mirror={mirror}");

                var query = MakeQuery(o + new Vector2(mirror * 9f, -1.8f), new Vector2(mirror * -1f, 0f), o.y + 10f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
                Assert.That(ok, Is.False, $"Slanted closed tunnel must reject (mirror={mirror}), got {res.RootPosition}");
            }
        }

        [Test]
        public void Finding2_DirectSweepAndThroughWall_StillEnforceZeroHeadroomPinch()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Direct sweep through zero-headroom horizontal slit ([-1,1]x[-2,-1.3] and [-1,1]x[1.3,2]) for Yue 0.8x2.5 r=0.05 (halfY=1.3)
            {
                Vector2 o = TestOrigin + new Vector2(2200f, 0f);
                CreateBox("SlitFloor", "Solid", o + new Vector2(0f, -1.65f), new Vector2(2f, 0.7f));
                CreateBox("SlitCeil", "Solid", o + new Vector2(0f, 1.65f), new Vector2(2f, 0.7f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: false, "Direct zero-headroom slit");
            }

            // Pure ThroughWall + zero-headroom slit after wall -> must still reject!
            {
                Vector2 o = TestOrigin + new Vector2(2200f, 100f);
                CreateBox("FullWall", "Solid", o + new Vector2(-1.5f, 0f), new Vector2(0.4f, 20f));
                CreateBox("SlitFloor", "Solid", o + new Vector2(0.5f, -1.65f), new Vector2(2f, 0.7f));
                CreateBox("SlitCeil", "Solid", o + new Vector2(0.5f, 1.65f), new Vector2(2f, 0.7f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: false, "ThroughWall + zero-headroom slit");
            }
        }

        [Test]
        public void Finding3_AnalyticMinimumStripPinch_Rejects1mmSlopeCircleAndAllows3mmCorridor()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Counterexample 3A: slope (-3,-6),(2,-6),(2,-2),(-3,3) + circle center (0, 4.07881746) r=0.45 -> min gap ~0.001 at x=-0.753553
            {
                Vector2 o = TestOrigin + new Vector2(2400f, 0f);
                CreatePolygon("SlopeSupport", "Solid", o, new[]
                {
                    new Vector2(-3f, -6f), new Vector2(2f, -6f), new Vector2(2f, -2f), new Vector2(-3f, 3f)
                });
                CreateCircle("CircleCeil", "Solid", o + new Vector2(0f, 4.07881746f), 0.45f);
                var body = CreatePlayerBody(o + new Vector2(-2f, 3.75f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-2f, 3.75f), o + new Vector2(4f, -5f), solid, air, expected: false, "1mm slope+circle interior pinch");
            }

            // Counterexample 3B: genuine 3mm corridor (ground [-6,0]x[-1,0], ceiling [-2,0]x[2.603,3.603]) at yHi=1.3015 -> allowed!
            {
                Vector2 o = TestOrigin + new Vector2(2400f, 100f);
                CreateBox("Floor3mm", "Solid", o + new Vector2(-3f, -0.5f), new Vector2(6f, 1f));
                CreateBox("Ceil3mm", "Solid", o + new Vector2(-1f, 3.103f), new Vector2(2f, 1f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 1.3015f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 1.3015f), o + new Vector2(3f, -2.5f), solid, air, expected: true, "3mm corridor at yHi=1.3015");
            }

            // Counterexample 3C: horizontal 1mm slit (gap = 0.001 <= 0.002) -> rejected!
            {
                Vector2 o = TestOrigin + new Vector2(2400f, 200f);
                CreateBox("Floor1mm", "Solid", o + new Vector2(0f, -1.6505f), new Vector2(2f, 0.7f)); // top = -1.3005
                CreateBox("Ceil1mm", "Solid", o + new Vector2(0f, 1.6505f), new Vector2(2f, 0.7f));   // bottom = +1.3005
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: false, "Horizontal 1mm slit");
            }
        }

        [Test]
        public void Finding4_SubMillimeterProjection_PreservesFixedIntentQUnderShelf()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;
            Vector2 o = TestOrigin + new Vector2(2600f, 0f);

            // Upper support [-7,-1]x[1,1.7], right wall [3.42,20]x[-20,20], shelf [3.2,3.4]x[0,0.2]
            CreateBox("UpperSup", "Solid", o + new Vector2(-4f, 1.35f), new Vector2(6f, 0.7f));
            CreateBox("RightWall", "Solid", o + new Vector2(11.71f, 0f), new Vector2(16.58f, 40f));
            CreateBox("Shelf", "Solid", o + new Vector2(3.3f, 0.1f), new Vector2(0.2f, 0.2f));
            var body = CreatePlayerBody(o + new Vector2(-4f, 3f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var query = MakeQuery(o + new Vector2(2.9505f, -3f), Vector2.zero, o.y + 10f, solid, air);
            bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
            Assert.That(ok, Is.False, $"Sub-mm wall projection must preserve Q under shelf instead of shifting to {res.RootPosition}");
            Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.IntentBlocked));
        }

        [Test]
        public void Finding5_ExactSupportContourContinuity_RejectsMidSpanCavityAndIsInvariantToBaseSplit()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Counterexample 5A: mid-span air cavity between pillars [0,3.4] and [5.8,6] -> MUST REJECT!
            {
                Vector2 o = TestOrigin + new Vector2(2800f, 0f);
                CreateBox("UpperPlate", "Solid", o + new Vector2(3f, -0.25f), new Vector2(6f, 0.5f));
                CreateBox("LowerPlate", "Solid", o + new Vector2(3f, -2.75f), new Vector2(6f, 0.5f));
                CreateBox("LeftPillar", "Solid", o + new Vector2(1.7f, -1.5f), new Vector2(3.4f, 2f));
                CreateBox("RightPillar", "Solid", o + new Vector2(5.9f, -1.5f), new Vector2(0.2f, 2f));
                var body = CreatePlayerBody(o + new Vector2(0.5f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0.5f, 1.31f), o + new Vector2(8.5f, -5.89f), solid, air, expected: false, "Mid-span air cavity");
            }

            // Counterexample 5B: wide unsplit base [-5,6]x[-4,-0.5] under step [0,6]x[-0.5,0] -> MUST SUCCEED identically to split base!
            {
                Vector2 o = TestOrigin + new Vector2(2800f, 100f);
                CreateBox("Step", "Solid", o + new Vector2(3f, -0.25f), new Vector2(6f, 0.5f));
                CreateBox("UnsplitBase", "Solid", o + new Vector2(0.5f, -2.25f), new Vector2(11f, 3.5f));
                var body = CreatePlayerBody(o + new Vector2(0.25f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0.25f, 1.31f), o + new Vector2(8.25f, -4f), solid, air, expected: true, "Unsplit wide base under step");
            }

            // Counterexample 5B split control: same base split at x=0 into [-5,0]x[-4,-0.5] and [0,6]x[-4,-0.5].
            {
                Vector2 o = TestOrigin + new Vector2(2800f, 200f);
                CreateBox("StepSplit", "Solid", o + new Vector2(3f, -0.25f), new Vector2(6f, 0.5f));
                CreateBox("BaseLeft", "Solid", o + new Vector2(-2.5f, -2.25f), new Vector2(5f, 3.5f));
                CreateBox("BaseRight", "Solid", o + new Vector2(3f, -2.25f), new Vector2(6f, 3.5f));
                var body = CreatePlayerBody(o + new Vector2(0.25f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0.25f, 1.31f), o + new Vector2(8.25f, -4f), solid, air, expected: true, "Split wide base under step");
            }
        }

        [Test]
        public void Finding6_ShallowStartRecovery_IsInvariantToFlatGroundSeamSplit()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Split flat ground at x=0: [-5,0]x[-4,0] and [0,6]x[-4,0], Yue at (-0.44, 1.27) (0.03u shallow overlap across seam)
            {
                Vector2 o = TestOrigin + new Vector2(3000f, 0f);
                CreateBox("GroundL", "Solid", o + new Vector2(-2.5f, -2f), new Vector2(5f, 4f));
                CreateBox("GroundR", "Solid", o + new Vector2(3f, -2f), new Vector2(6f, 4f));
                var body = CreatePlayerBody(o + new Vector2(-0.44f, 1.27f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(4f, 1.33f), Vector2.zero, o.y + 10f, solid, air);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res), Is.True,
                    $"Rounded body on split ground seam must recover, got {res.Failure}");
            }

            // Sharp body (edgeRadius=0) with 0.008u shallow overlap across x=0 seam
            {
                Vector2 o = TestOrigin + new Vector2(3000f, 100f);
                CreateBox("GroundL", "Solid", o + new Vector2(-2.5f, -2f), new Vector2(5f, 4f));
                CreateBox("GroundR", "Solid", o + new Vector2(3f, -2f), new Vector2(6f, 4f));
                var body = CreatePlayerBody(o + new Vector2(-0.398f, 1.242f), new Vector2(0.8f, 2.5f), 0f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(4f, 1.33f), Vector2.zero, o.y + 10f, solid, air);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res), Is.True,
                    $"Sharp body on split ground seam must recover, got {res.Failure}");
            }
        }

        [Test]
        public void Finding7_AscendingRampSeed_RejectedIdenticallyUnsplitAndSplit()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            {
                Vector2 o = TestOrigin + new Vector2(3200f, 0f);
                CreatePolygon("AscendingRamp", "Solid", o, new[]
                {
                    new Vector2(-2f, -3f), new Vector2(2f, -3f), new Vector2(2f, 0f), new Vector2(-2f, -2f)
                });
                var body = CreatePlayerBody(o + new Vector2(-1f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-1f, 1.31f), o + new Vector2(4f, -3f), solid, air, expected: false, "Unsplit ascending ramp");
            }

            {
                Vector2 o = TestOrigin + new Vector2(3200f, 100f);
                CreatePolygon("AscendingRampLeft", "Solid", o, new[]
                {
                    new Vector2(-2f, -3f), new Vector2(0f, -3f), new Vector2(0f, -1f), new Vector2(-2f, -2f)
                });
                CreatePolygon("AscendingRampRight", "Solid", o, new[]
                {
                    new Vector2(0f, -3f), new Vector2(2f, -3f), new Vector2(2f, 0f), new Vector2(0f, -1f)
                });
                var body = CreatePlayerBody(o + new Vector2(-1f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-1f, 1.31f), o + new Vector2(4f, -3f), solid, air, expected: false, "Split ascending ramp");
            }
        }

        [Test]
        public void Finding8_ThroughWall_IsInvariantToHorizontalSplitAndSeparateShelfAttachment()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Split wall horizontally at y=0 -> still full-height ThroughWall!
            {
                Vector2 o = TestOrigin + new Vector2(3400f, 0f);
                CreateBox("WallBottom", "Solid", o + new Vector2(0f, -5f), new Vector2(0.5f, 10f));
                CreateBox("WallTop", "Solid", o + new Vector2(0f, 5f), new Vector2(0.5f, 10f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Horizontally split full wall");
            }

            // Full wall with separate flush side shelf [0.25,2]x[1.6,2] inside motion band -> MUST REJECT!
            {
                Vector2 o = TestOrigin + new Vector2(3400f, 100f);
                CreateBox("FullWall", "Solid", o + new Vector2(0f, 0f), new Vector2(0.5f, 20f));
                CreateBox("AttachedShelf", "Solid", o + new Vector2(1.125f, 1.8f), new Vector2(1.75f, 0.4f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 2f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 2f), o + new Vector2(4f, -2f), solid, air, expected: false, "Wall with separate flush shelf in band");
            }
        }

        [Test]
        public void Finding9_RoundedEdgeRadiusPlatform_PreservesSupportExemptionAcrossRadii()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            float[] radii = { 0f, 0.01f, 0.025f, 0.05f };
            for (int i = 0; i < radii.Length; i++)
            {
                float r = radii[i];
                Vector2 o = TestOrigin + new Vector2(3600f, i * 40f);
                // Outer box stays [-6, 0] x [-1, 0] while edgeRadius varies.
                var plat = CreateBox("RoundedPlat", "Solid", o + new Vector2(-3f, -0.5f), new Vector2(6f - 2f * r, 1f - 2f * r));
                plat.edgeRadius = r;
                var body = CreatePlayerBody(o + new Vector2(-4f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 1.31f), o + new Vector2(3f, -2.5f), solid, air, expected: true, $"Rounded platform r={r}");
            }
        }

        [Test]
        public void Finding10_SevenBySevenAdjacentTiles_CompactsDuplicateEventsWithoutOverflow()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;
            Vector2 o = TestOrigin + new Vector2(3800f, 0f);

            // 7x7 = 49 adjacent 1x1 boxes covering [0,7] x [-7,0]
            for (int ix = 0; ix < 7; ix++)
                for (int iy = 0; iy < 7; iy++)
                    CreateBox($"Tile_{ix}_{iy}", "Solid", o + new Vector2(ix + 0.5f, -iy - 0.5f), Vector2.one);

            var body = CreatePlayerBody(o + new Vector2(0.5f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            AssertSymmetricResult(body, o + new Vector2(0.5f, 1.31f), o + new Vector2(8f, -5.67f), solid, air, expected: true, "7x7 adjacent tiles");
        }

        [Test]
        public void Finding11_TwoCircularObstacles_FindsOptimalCircleCircleIntersectionQ()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;
            Vector2 o = TestOrigin + new Vector2(4000f, 0f);

            CreateCircle("TopCircle", "Solid", o + new Vector2(0f, 1.68f), 0.42f);
            CreateCircle("BotCircle", "Solid", o + new Vector2(0f, -1.68f), 0.42f);
            var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var query = MakeQuery(o, Vector2.zero, o.y + 10f, solid, air);
            bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
            Assert.That(ok, Is.True, $"Expected circle-circle intersection Q, got {res.Failure}");
            // Optimal |x - o.x| ~ 0.4 + sqrt(0.49^2 - 0.43^2) = 0.6349 (vs axial fallback 0.8902).
            Assert.That(Mathf.Abs(res.RootPosition.x - o.x), Is.LessThan(0.68f), $"Got suboptimal landing {res.RootPosition}");
        }

        [Test]
        public void Finding13_BudgetReporting_ExactBudgetSucceedsWithoutExhaustionAndTruncationReportsBudgetExhausted()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;
            Vector2 o = TestOrigin + new Vector2(4200f, 0f);
            CreateBox("Ground", "Solid", o + new Vector2(0f, -6f), new Vector2(40f, 12f)); // top = 0
            var body = CreatePlayerBody(o + new Vector2(-3f, 1.33f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            // Exact budget = 1 when preferred point is directly valid -> Succeeded=true, BudgetExhausted=false!
            var exactQuery = new TeleportLandingQuery2D(
                o + new Vector2(2f, 1.33f), Vector2.zero, 9.6f, 0.02f, o.y + 10f,
                solid, solid, air, solid, default, null, null, maximumCandidatesPerSide: 1);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in exactQuery, out var exactRes), Is.True);
            Assert.That(exactRes.BudgetExhausted, Is.False);

            // Budget = 1 when preferred point is blocked (with unexamined projections remaining) -> Failure=BudgetExhausted, BudgetExhausted=true!
            var tightQuery = new TeleportLandingQuery2D(
                o + new Vector2(2f, 0.5f), Vector2.zero, 9.6f, 0.02f, o.y + 10f,
                solid, solid, air, solid, default, null, null, maximumCandidatesPerSide: 1);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in tightQuery, out var tightRes), Is.False);
            Assert.That(tightRes.BudgetExhausted, Is.True);
            Assert.That(tightRes.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted));
        }

        [Test]
        public void R2_Important1_SlopedBottomCavity_RejectedIdenticallyWholeAndSplitBase()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Whole bottom plate [0,6]x[-3,-2.5] under sloped-bottom support (0,-3),(6,-2.4),(6,-0.5),(0,-0.5).
            {
                Vector2 o = Vector2.zero;
                CreateBox("UpperSlab", "Solid", o + new Vector2(3f, -0.25f), new Vector2(6f, 0.5f));
                CreateBox("BottomSlabWhole", "Solid", o + new Vector2(3f, -2.75f), new Vector2(6f, 0.5f));
                CreatePolygon("SlopedSupport", "Solid", o, new[]
                {
                    new Vector2(0f, -3f), new Vector2(6f, -2.4f), new Vector2(6f, -0.5f), new Vector2(0f, -0.5f)
                });
                var body = CreatePlayerBody(o + new Vector2(0.5f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0.5f, 1.31f), o + new Vector2(8.5f, -5.89f), solid, air, expected: false, "Sloped-bottom cavity (whole base)");
                var q = MakeQuery(o + new Vector2(8.5f, -5.89f), Vector2.zero, o.y + 10f, solid, air);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.IntentBlocked));
            }

            // Split bottom plate at x=5.5 -> MUST match whole identically.
            {
                Vector2 o = new Vector2(100f, 0f);
                CreateBox("UpperSlabS", "Solid", o + new Vector2(3f, -0.25f), new Vector2(6f, 0.5f));
                CreateBox("BottomSlabL", "Solid", o + new Vector2(2.75f, -2.75f), new Vector2(5.5f, 0.5f));
                CreateBox("BottomSlabR", "Solid", o + new Vector2(5.75f, -2.75f), new Vector2(0.5f, 0.5f));
                CreatePolygon("SlopedSupportS", "Solid", o, new[]
                {
                    new Vector2(0f, -3f), new Vector2(6f, -2.4f), new Vector2(6f, -0.5f), new Vector2(0f, -0.5f)
                });
                var body = CreatePlayerBody(o + new Vector2(0.5f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0.5f, 1.31f), o + new Vector2(8.5f, -5.89f), solid, air, expected: false, "Sloped-bottom cavity (split base)");
            }
        }

        [Test]
        public void R2_Important2_StandaloneZeroThicknessOutlineBaffle_RejectedForVerticalAndClosedBox()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // (a) Standalone zero-radius vertical EdgeCollider2D baffle (0.8,-2.9)->(0.8,-1.1)
            {
                Vector2 o = Vector2.zero;
                CreateBox("UpperPlat", "Solid", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f));
                CreateBox("LowerGround", "Solid", o + new Vector2(4f, -3.5f), new Vector2(20f, 0.6f));
                CreateEdge("VerticalBaffle", "Solid", o, 0f,
                    new[] { new Vector2(0.8f, -2.9f), new Vector2(0.8f, -1.1f) });
                var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(3.4f, -2.53f), solid, air, expected: false, "Standalone vertical zero-radius Outline baffle");
            }

            // (b) Standalone zero-radius closed rectangle Outline [0.55,1.05]x[-2.9,-1.1]
            {
                Vector2 o = new Vector2(100f, 0f);
                CreateBox("UpperPlat2", "Solid", o + new Vector2(-4f, 0f), new Vector2(6f, 0.6f));
                CreateBox("LowerGround2", "Solid", o + new Vector2(4f, -3.5f), new Vector2(20f, 0.6f));
                CreateEdge("ClosedBoxOutline", "Solid", o, 0f, new[]
                {
                    new Vector2(0.55f, -2.9f), new Vector2(1.05f, -2.9f),
                    new Vector2(1.05f, -1.1f), new Vector2(0.55f, -1.1f),
                    new Vector2(0.55f, -2.9f)
                });
                var body = CreatePlayerBody(o + new Vector2(-4f, 0.95f), new Vector2(0.8f, 1.2f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 0.95f), o + new Vector2(3.4f, -2.53f), solid, air, expected: false, "Standalone closed box zero-radius Outline");
            }
        }

        [Test]
        public void R2_Important3_OuterContourOverflow_NeverLeaksPartialCacheToMirroredSide()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            for (int c = 0; c < 2; c++)
            {
                int squareCount = c == 0 ? 508 : 509;
                Vector2 o = new Vector2(0f, c * 100f);

                // Rounded box [-2,-1.75]x[3,3.25], r=0.05 (adds 4 raw edges + 4 corner arcs)
                var rbox = CreateBox($"RBox_{c}", "Solid", o + new Vector2(-1.875f, 3.125f), new Vector2(0.15f, 0.15f));
                rbox.edgeRadius = 0.05f;

                // Single multi-path PolygonCollider2D holding 508 or 509 separated 0.25x0.25 squares.
                var gridGo = new GameObject($"ManySquares_{c}");
                gridGo.layer = ResolveTestLayer("Solid");
                gridGo.transform.position = o;
                var multiPoly = gridGo.AddComponent<PolygonCollider2D>();
                multiPoly.pathCount = squareCount;
                for (int i = 0; i < squareCount; i++)
                {
                    float bx = 1f + 0.4f * (i % 23);
                    float by = 3f + 0.4f * (i / 23);
                    multiPoly.SetPath(i, new[]
                    {
                        new Vector2(bx, by), new Vector2(bx + 0.25f, by),
                        new Vector2(bx + 0.25f, by + 0.25f), new Vector2(bx, by + 0.25f)
                    });
                }
                createdObjects.Add(gridGo);

                // Full-height wall [-0.25,0.25]x[-10,10] + attached shelf [0.2,2]x[0.5,1] inside motion band.
                CreateBox($"Wall_{c}", "Solid", o + new Vector2(0f, 0f), new Vector2(0.5f, 20f));
                CreateBox($"Shelf_{c}", "Solid", o + new Vector2(1.1f, 0.75f), new Vector2(1.8f, 0.5f));

                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var query = MakeQuery(o + new Vector2(4f, 0f), new Vector2(1f, 0f), o.y + 10f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in query, out var res);
                Assert.That(ok, Is.False, $"squareCount={squareCount}: attached shelf / contour overflow must NEVER pass mirrored side (got {res.RootPosition})");
                if (squareCount == 508)
                {
                    Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.IntentBlocked), "508 squares must fit in 2048 outer edges and reject shelf via IntentBlocked");
                    Assert.That(res.BudgetExhausted, Is.False);
                }
                else
                {
                    Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.GeometryOverflow));
                    Assert.That(res.BudgetExhausted, Is.True);
                }
            }
        }

        [Test]
        public void R2_Important4_ThreeCircularObstacles_AllSixPermutationsYieldIdenticalQAndIntent()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            Vector2[] circleCenters =
            {
                new Vector2(0f, 1.68f),
                new Vector2(0.3f, 0.8f),
                new Vector2(0f, -1.68f)
            };
            int[][] perms =
            {
                new[] { 0, 1, 2 }, new[] { 0, 2, 1 },
                new[] { 1, 0, 2 }, new[] { 1, 2, 0 },
                new[] { 2, 0, 1 }, new[] { 2, 1, 0 }
            };

            for (int p = 0; p < perms.Length; p++)
            {
                Vector2 o = new Vector2(p * 60f, 0f);
                CreateBox($"Upper_{p}", "Solid", o + new Vector2(-4f, 2.45f), new Vector2(4f, 0.5f));
                for (int k = 0; k < 3; k++)
                    CreateCircle($"C_{p}_{k}", "Solid", o + circleCenters[perms[p][k]], 0.42f);

                var body = CreatePlayerBody(o + new Vector2(-4f, 4.01f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                var q = MakeQuery(o, Vector2.zero, o.y + 1.32f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res);
                Assert.That(ok, Is.False, $"Permutation {p} must pick true nearest Q and reject with IntentBlocked (got {res.RootPosition})");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.IntentBlocked), $"Permutation {p}");
            }
        }

        [Test]
        public void R2_Important5_SingleVerticalWallTangent_AllowsMoveAwayTowardAndVerticalSlide()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Single vertical wall [-1.4375,-0.4375]x[-5,5], body 0.75x1.25 r=0.0625 -> C-space right face at x=0.
            {
                Vector2 o = Vector2.zero;
                CreateBox("LeftWall", "Solid", o + new Vector2(-0.9375f, 0f), new Vector2(1f, 10f));
                var body = CreatePlayerBody(o, new Vector2(0.75f, 1.25f), 0.0625f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o, o + new Vector2(3f, 0f), solid, air, expected: true, "Tangent away from single vertical wall");
                AssertSymmetricResult(body, o + new Vector2(0f, 1f), o + new Vector2(0f, -1f), solid, air, expected: true, "Vertical slide along single wall");
                var q = MakeQuery(o + new Vector2(3f, 0f), Vector2.zero, o.y + 10f, solid, air);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"Weapon move away from tangent wall failed: {res.Failure}");
            }

            // Control 1: 1mm opposite-side vertical slit -> MUST REJECT vertical slide.
            {
                Vector2 o = new Vector2(60f, 0f);
                CreateBox("SlitLeft", "Solid", o + new Vector2(-0.9375f, 0f), new Vector2(1f, 10f));
                CreateBox("SlitRight", "Solid", o + new Vector2(0.9385f, 0f), new Vector2(1f, 10f));
                var body = CreatePlayerBody(o + new Vector2(0.0005f, 1f), new Vector2(0.75f, 1.25f), 0.0625f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0.0005f, 1f), o + new Vector2(0.0005f, -1f), solid, air, expected: false, "1mm vertical slit pinch");
            }

            // Control 2: Walking horizontally across flush floor seam MUST STILL SUCCEED!
            {
                Vector2 o = new Vector2(120f, 0f);
                CreateBox("FloorL", "Solid", o + new Vector2(-1f, -2.6875f), new Vector2(2f, 4f));
                CreateBox("FloorR", "Solid", o + new Vector2(1f, -2.6875f), new Vector2(2f, 4f));
                var body = CreatePlayerBody(o + new Vector2(-1f, 0f), new Vector2(0.75f, 1.25f), 0.0625f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-1f, 0f), o + new Vector2(1f, 0f), solid, air, expected: true, "Horizontal walk across flush floor seam");
            }
        }

        [Test]
        public void R2_Important6_OutOfBandWallContact_SlopedFloorDoesNotCancelThroughWall()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Whole sloped floor touching wall ONLY below bandMinY=-1.3 (max contact y=-2.3), while far end enters band (y=-0.8).
            {
                Vector2 o = Vector2.zero;
                CreateBox("Wall", "Solid", o, new Vector2(0.5f, 20f));
                CreatePolygon("SlopedFloorWhole", "Solid", o, new[]
                {
                    new Vector2(0.25f, -3f), new Vector2(6.25f, -3f),
                    new Vector2(6.25f, -0.8f), new Vector2(0.25f, -2.3f)
                });
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Out-of-band sloped floor (whole)");
            }

            // Split sloped floor at x=3.25 -> identical ThroughWall result.
            {
                Vector2 o = new Vector2(80f, 0f);
                CreateBox("WallS", "Solid", o, new Vector2(0.5f, 20f));
                CreatePolygon("SlopedFloorL", "Solid", o, new[]
                {
                    new Vector2(0.25f, -3f), new Vector2(3.25f, -3f),
                    new Vector2(3.25f, -1.55f), new Vector2(0.25f, -2.3f)
                });
                CreatePolygon("SlopedFloorR", "Solid", o, new[]
                {
                    new Vector2(3.25f, -3f), new Vector2(6.25f, -3f),
                    new Vector2(6.25f, -0.8f), new Vector2(3.25f, -1.55f)
                });
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Out-of-band sloped floor (split)");
            }
        }

        [Test]
        public void R2_Important7_OverlappingDecompositions_WallAndRoundedPlatformAreInvariant()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // (a) Overlapping vertical wall [-0.25,0.25]x[-10,0.1] + [-0.25,0.25]x[0,10] -> ThroughWall succeeds!
            {
                Vector2 o = Vector2.zero;
                CreateBox("WallBotOv", "Solid", o + new Vector2(0f, -4.95f), new Vector2(0.5f, 10.1f));
                CreateBox("WallTopOv", "Solid", o + new Vector2(0f, 5f), new Vector2(0.5f, 10f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Overlapping split wall");
            }

            // (b) Overlapping rounded platform cores [-5.95,-2.95] + [-3.05,-0.05], y=[-0.95,-0.05], r=0.05 -> succeeds!
            {
                Vector2 o = new Vector2(60f, 0f);
                var p0 = CreateBox("RPlat0", "Solid", o + new Vector2(-4.45f, -0.5f), new Vector2(3f, 0.9f));
                p0.edgeRadius = 0.05f;
                var p1 = CreateBox("RPlat1", "Solid", o + new Vector2(-1.55f, -0.5f), new Vector2(3f, 0.9f));
                p1.edgeRadius = 0.05f;
                var body = CreatePlayerBody(o + new Vector2(-4f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 1.31f), o + new Vector2(3f, -2.5f), solid, air, expected: true, "Overlapping rounded platform");
            }

            // (c) Control: truly protruding shelf [0.2,2]x[0.5,1] overlapping wall [-0.25,0.25]x[-10,10] -> MUST REJECT!
            {
                Vector2 o = new Vector2(120f, 0f);
                CreateBox("WallC", "Solid", o, new Vector2(0.5f, 20f));
                CreateBox("ShelfC", "Solid", o + new Vector2(1.1f, 0.75f), new Vector2(1.8f, 0.5f));
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: false, "Protruding overlapping shelf");
            }
        }

        [Test]
        public void R2_Important8_RoundedOutlineCorner_PreservesEndcapArcAndStepSupport()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            float[] radii = { 0f, 0.05f };
            for (int i = 0; i < radii.Length; i++)
            {
                float r = radii[i];
                Vector2 o = new Vector2(i * 60f, 0f);
                CreateEdge($"EdgeH_{i}", "Solid", o, r,
                    new[] { new Vector2(-6f, -r), new Vector2(0f, -r) });
                CreateEdge($"EdgeV_{i}", "Solid", o, r,
                    new[] { new Vector2(0f, -r), new Vector2(0f, -4f) });
                var body = CreatePlayerBody(o + new Vector2(-4f, 1.31f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 1.31f), o + new Vector2(3f, -2.5f), solid, air, expected: true, $"EdgeCollider2D corner r={r}");
            }
        }

        [Test]
        public void R2_Important9_RoundedVerticalWall_OutOfBandCornerArcsDoNotCancelThroughWall()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Core half-height 1.31 (> bandMaxY=1.30): corner arcs [1.31, 1.36] are strictly outside band -> MUST PASS!
            {
                Vector2 o = Vector2.zero;
                var w = CreateBox("RoundedWallOut", "Solid", o, new Vector2(0.4f, 2.62f));
                w.edgeRadius = 0.05f;
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Rounded wall with arcs outside band");
            }

            // Core half-height 1.30 (exact boundary): corner arcs [1.30, 1.35] outside open band -> MUST PASS!
            {
                Vector2 o = new Vector2(60f, 0f);
                var w = CreateBox("RoundedWallBoundary", "Solid", o, new Vector2(0.4f, 2.60f));
                w.edgeRadius = 0.05f;
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: true, "Rounded wall with arcs on band boundary");
            }

            // Core half-height 1.25 (< bandMaxY=1.30): corner arcs [1.25, 1.30] intrude into open band -> MUST REJECT!
            {
                Vector2 o = new Vector2(120f, 0f);
                var w = CreateBox("RoundedWallIn", "Solid", o, new Vector2(0.4f, 2.50f));
                w.edgeRadius = 0.05f;
                var body = CreatePlayerBody(o + new Vector2(-3f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f), solid, air, expected: false, "Rounded wall with arcs inside band");
            }
        }

        [Test]
        public void R2_Minor1_SharpVValleySteepSlopes_RejectsShallowStartRecovery()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            Vector2 o = Vector2.zero;
            CreatePolygon("LeftSteep", "Solid", o, new[]
            {
                new Vector2(-2f, -3f), new Vector2(0f, -3f), new Vector2(0f, -1.2f), new Vector2(-2f, 4.8f)
            });
            CreatePolygon("RightSteep", "Solid", o, new[]
            {
                new Vector2(0f, -3f), new Vector2(2f, -3f), new Vector2(2f, 4.8f), new Vector2(0f, -1.2f)
            });

            var body = CreatePlayerBody(o + new Vector2(0.0005f, 1.3915f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var q = MakeQuery(o + new Vector2(0.0005f, 4f), Vector2.zero, o.y + 10f, solid, air);
            bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res);
            Assert.That(ok, Is.False, "Sharp V-valley of slope +-3 must NOT recover as floor support");
            Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
        }

        [Test]
        public void R2_Minor2_TinyNonZeroDisplacementInPinch_StillEnforcesPinchClearance()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;
            Vector2 o = Vector2.zero;

            // Floor [-1,1]x[-2,-1.30095], Ceiling [-1,1]x[1.30095,2] -> 0.0019 <= PinchEps(0.002).
            CreateBox("PinchFloor", "Solid", o + new Vector2(0f, -1.650475f), new Vector2(2f, 0.69905f));
            CreateBox("PinchCeil", "Solid", o + new Vector2(0f, 1.650475f), new Vector2(2f, 0.69905f));
            var body = CreatePlayerBody(o, new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            AssertSymmetricResult(body, o, o + new Vector2(0.000005f, 0f), solid, air, expected: false, "5e-6 move in 1.9mm pinch");
            AssertSymmetricResult(body, o, o + new Vector2(0.000015f, 0f), solid, air, expected: false, "1.5e-5 move in 1.9mm pinch");
        }

        [Test]
        public void R2_Minor3And4_GeometryHelpers_FullEventDuplicateAndZeroLengthSegmentDistance()
        {
            Assembly asm = typeof(TeleportLandingModel2D).Assembly;
            Type geomType = asm.GetType("ZeroEngine.Pathfinding2D.TeleportCspaceGeometry2D", throwOnError: true);
            Type vecType = asm.GetType("ZeroEngine.Pathfinding2D.Vec2D", throwOnError: true);
            Type primType = asm.GetType("ZeroEngine.Pathfinding2D.ConvexPrimitive2D", throwOnError: true);
            Type aabbType = asm.GetType("ZeroEngine.Pathfinding2D.Aabb2D", throwOnError: true);

            // Minor 3: Full 2048-unique event array accepts duplicate 1.5 without overflow, rejects new unique 3.5.
            MethodInfo tryAdd = geomType.GetMethod("TryAddEventX", BindingFlags.Public | BindingFlags.Static);
            Assert.That(tryAdd, Is.Not.Null);
            double[] events = new double[2048];
            int count = 0;
            for (int i = 0; i < 2048; i++)
            {
                object[] args = { i * 0.001, 0.0, 5.0, events, count };
                Assert.That((bool)tryAdd.Invoke(null, args), Is.True);
                count = (int)args[4];
            }
            Assert.That(count, Is.EqualTo(2048));
            {
                object[] dupArgs = { 1.5, 0.0, 5.0, events, count };
                Assert.That((bool)tryAdd.Invoke(null, dupArgs), Is.True, "Duplicate in full unique array must succeed");
                Assert.That((int)dupArgs[4], Is.EqualTo(2048));
            }
            {
                object[] newArgs = { 3.5, 0.0, 5.0, events, count };
                Assert.That((bool)tryAdd.Invoke(null, newArgs), Is.False, "New unique value past capacity must overflow");
            }

            // Minor 4: Zero-length segment a=b=(0,4) to square [-1,1]^2 (r=0) returns exact point distance 3.0.
            MethodInfo segSd = geomType.GetMethod("SegmentSignedDistanceToConvex", BindingFlags.Public | BindingFlags.Static);
            Assert.That(segSd, Is.Not.Null);
            Array pool = Array.CreateInstance(vecType, 4);
            pool.SetValue(Activator.CreateInstance(vecType, -1.0, -1.0), 0);
            pool.SetValue(Activator.CreateInstance(vecType, 1.0, -1.0), 1);
            pool.SetValue(Activator.CreateInstance(vecType, 1.0, 1.0), 2);
            pool.SetValue(Activator.CreateInstance(vecType, -1.0, 1.0), 3);

            object square = Activator.CreateInstance(primType);
            primType.GetField("VertexOffset").SetValue(square, 0);
            primType.GetField("VertexCount").SetValue(square, 4);
            primType.GetField("Radius").SetValue(square, 0.0);
            primType.GetField("Aabb").SetValue(square, Activator.CreateInstance(aabbType, -1.0, -1.0, 1.0, 1.0));

            object pt = Activator.CreateInstance(vecType, 0.0, 4.0);
            double sd = (double)segSd.Invoke(null, new[] { pt, pt, square, pool });
            Assert.That(sd, Is.EqualTo(3.0).Within(1e-9));
        }

        [Test]
        public void R2_Minor5_PrimaryBudgetExhausted_PreservedWhenMirroredSideFailsNormally()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;
            Vector2 o = Vector2.zero;

            // Obstacles [2,3]x[0.5,1] and [-1.1,-0.9]x[0.5,1], start (0.05,0), target (0,0), offset (2,0), highestCentreY=1.32.
            CreateBox("ObsRight", "Solid", o + new Vector2(2.5f, 0.75f), new Vector2(1f, 0.5f));
            CreateBox("ObsLeft", "Solid", o + new Vector2(-1f, 0.75f), new Vector2(0.2f, 0.5f));
            var body = CreatePlayerBody(o + new Vector2(0.05f, 0f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var tightQuery = new TeleportLandingQuery2D(
                o, new Vector2(2f, 0f), 9.6f, 0.02f, o.y + 1.32f,
                solid, solid, air, solid, default, null, null, maximumCandidatesPerSide: 1);
            bool tightOk = TeleportLandingModel2D.TryResolve(body.transform, body, in tightQuery, out var tightRes);
            Assert.That(tightOk, Is.False);
            Assert.That(tightRes.BudgetExhausted, Is.True);
            Assert.That(tightRes.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted),
                "Primary-side BudgetExhausted must not be overwritten by mirrored-side IntentBlocked");

            var fullQuery = new TeleportLandingQuery2D(
                o, new Vector2(2f, 0f), 9.6f, 0.02f, o.y + 1.32f,
                solid, solid, air, solid, default, null, null, maximumCandidatesPerSide: 96);
            bool fullOk = TeleportLandingModel2D.TryResolve(body.transform, body, in fullQuery, out var fullRes);
            Assert.That(fullOk, Is.True, $"Full budget should succeed, got {fullRes.Failure}");
            Assert.That(fullRes.BudgetExhausted, Is.False);
        }

        private EdgeCollider2D CreateEdge(string name, string layerName, Vector2 pos, float edgeRadius, Vector2[] points)
        {
            var go = new GameObject(name);
            go.layer = ResolveTestLayer(layerName);
            go.transform.position = pos;
            var edge = go.AddComponent<EdgeCollider2D>();
            edge.edgeRadius = edgeRadius;
            edge.points = points;
            createdObjects.Add(go);
            return edge;
        }

        private PolygonCollider2D CreatePolygon(string name, string layerName, Vector2 pos, Vector2[] path)
        {
            var go = new GameObject(name);
            go.layer = ResolveTestLayer(layerName);
            go.transform.position = pos;
            var poly = go.AddComponent<PolygonCollider2D>();
            poly.SetPath(0, path);
            createdObjects.Add(go);
            return poly;
        }

        private CircleCollider2D CreateCircle(string name, string layerName, Vector2 pos, float radius)
        {
            var go = new GameObject(name);
            go.layer = ResolveTestLayer(layerName);
            go.transform.position = pos;
            var circle = go.AddComponent<CircleCollider2D>();
            circle.radius = radius;
            createdObjects.Add(go);
            return circle;
        }

        private static void AssertSymmetricResult(
            Collider2D body, Vector2 a, Vector2 b, LayerMask solid, LayerMask air, bool expected, string label)
        {
            bool ab = TeleportLandingModel2D.IsSymmetricMonotoneReachable(body.transform, body, a, b, solid, air);
            bool ba = TeleportLandingModel2D.IsSymmetricMonotoneReachable(body.transform, body, b, a, solid, air);
            Assert.That(ab, Is.EqualTo(ba), $"{label}: Reachable(A,B)={ab} != Reachable(B,A)={ba}");
            Assert.That(ab, Is.EqualTo(expected), $"{label}: expected {expected}, got {ab}");
        }

        [Test]
        public void R3_I1_MultiStepSolidStaircase_StripBoundaryDoesNotExtrapolateHigherStepTop()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // (a) Astra exact 3-step adjacent rectangles: [-5,0]x[-5,0], [0,3]x[-5,-1], [3,8]x[-7,-5]
            {
                Vector2 o = Vector2.zero;
                CreateBox("Step0", "Solid", o + new Vector2(-2.5f, -2.5f), new Vector2(5f, 5f));
                CreateBox("Step1", "Solid", o + new Vector2(1.5f, -3f), new Vector2(3f, 4f));
                CreateBox("Step2", "Solid", o + new Vector2(5.5f, -6f), new Vector2(5f, 2f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 1.33f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 1.33f), o + new Vector2(5f, -3.67f), solid, air, expected: true, "3-step staircase adjacent boxes");
                var q = MakeQuery(o + new Vector2(5f, -3.67f), Vector2.zero, o.y + 10f, solid, air);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"3-step staircase weapon query rejected: {res.Failure}");
            }

            // (b) Equivalent decomposition: wide base [-5,3]x[-5,-1] + upper slab [-5,0]x[-1,0] + lower step [3,8]x[-7,-5]
            {
                Vector2 o = new Vector2(80f, 0f);
                CreateBox("WideBase", "Solid", o + new Vector2(-1f, -3f), new Vector2(8f, 4f));
                CreateBox("UpperStep", "Solid", o + new Vector2(-2.5f, -0.5f), new Vector2(5f, 1f));
                CreateBox("LowerStep", "Solid", o + new Vector2(5.5f, -6f), new Vector2(5f, 2f));
                var body = CreatePlayerBody(o + new Vector2(-4f, 1.33f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-4f, 1.33f), o + new Vector2(5f, -3.67f), solid, air, expected: true, "3-step staircase wide base decomposition");
            }

            // (c) RoomFight6_005 long-span upper-far-right x=56 -> lower x=27 (previously rejected at x=40-1e-5!)
            {
                Vector2 o = new Vector2(0f, 120f);
                BuildThreeStepCompositeTerrace(o, CompositeCollider2D.GeometryType.Polygons);
                var body = CreatePlayerBody(o + new Vector2(56f, 4.33f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(56f, 4.33f), o + new Vector2(27f, 0.33f), solid, air, expected: true, "RoomFight6_005 x=56 -> x=27");
            }
        }

        [Test]
        public void R3_I4_Dense64And65SegmentOutlinePlusTwoCircles_OrderInvariantQAndIntent()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            int[] segmentCounts = { 63, 64, 65 };
            for (int si = 0; si < segmentCounts.Length; si++)
            {
                int segs = segmentCounts[si];
                for (int order = 0; order < 2; order++)
                {
                    Vector2 o = new Vector2((si * 2 + order) * 60f, 0f);
                    var pts = new Vector2[segs + 1];
                    for (int k = 0; k <= segs; k++)
                        pts[k] = new Vector2(0.25f, -0.5f + (float)k / segs);

                    if (order == 0)
                    {
                        CreateEdge($"DenseOutline_{segs}_{order}", "Solid", o, 0f, pts);
                        CreateCircle($"TopC_{segs}_{order}", "Solid", o + new Vector2(0f, 1.68f), 0.42f);
                        CreateCircle($"BotC_{segs}_{order}", "Solid", o + new Vector2(0f, -1.68f), 0.42f);
                    }
                    else
                    {
                        CreateCircle($"TopC_{segs}_{order}", "Solid", o + new Vector2(0f, 1.68f), 0.42f);
                        CreateCircle($"BotC_{segs}_{order}", "Solid", o + new Vector2(0f, -1.68f), 0.42f);
                        CreateEdge($"DenseOutline_{segs}_{order}", "Solid", o, 0f, pts);
                    }

                    var body = CreatePlayerBody(o + new Vector2(-3f, 4f), new Vector2(0.8f, 2.5f), 0.05f);
                    Physics2D.SyncTransforms();

                    var q = MakeQuery(o, Vector2.zero, o.y + 1.32f, solid, air);
                    bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res);
                    string tag = $"segs={segs}, order={order}";
                    Assert.That(ok, Is.False, $"{tag} must reject blocked intent instead of shifting Q to {res.RootPosition}");
                    Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.IntentBlocked), tag);
                    Assert.That(res.BudgetExhausted, Is.False, tag);
                }
            }
        }

        [Test]
        public void R3_I5_OffsetRoundedCornersVerticalPinch_RejectsSub2mmAndAllowsAbove2mm()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // Body 0.75x1.25 r=0.0625 moving vertically along x=0 from (0,3) to (0,-3).
            // Inner Y = +-0.625 (1mm straight slit -> false), +-0.63 (~1.40mm rounded-corner pinch -> false), +-0.645 (~7.57mm -> true).
            var cases = new (float innerY, bool expected, string label)[]
            {
                (0.625f, false, "1.0mm straight vertical slit"),
                (0.630f, false, "1.40mm offset rounded-corner pinch"),
                (0.645f, true,  "7.57mm clear rounded-corner vertical corridor")
            };

            for (int i = 0; i < cases.Length; i++)
            {
                var c = cases[i];
                Vector2 o = new Vector2(i * 60f, 0f);
                float h = 2f - c.innerY;
                float cy = 0.5f * (2f + c.innerY);
                CreateBox($"LL_{i}", "Solid", o + new Vector2(-0.938f, -cy), new Vector2(1f, h));
                CreateBox($"UR_{i}", "Solid", o + new Vector2(0.938f, cy), new Vector2(1f, h));
                var body = CreatePlayerBody(o + new Vector2(0f, 3f), new Vector2(0.75f, 1.25f), 0.0625f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0f, 3f), o + new Vector2(0f, -3f), solid, air, expected: c.expected, c.label);
                var q = MakeQuery(o + new Vector2(0f, -3f), Vector2.zero, o.y + 10f, solid, air);
                bool ok = TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res);
                Assert.That(ok, Is.EqualTo(c.expected), $"Weapon query for {c.label} returned {ok} ({res.Failure})");
            }
        }

        [Test]
        public void R3_I7_SlantedPolygonTouchingWallOutsideBand_ThroughWallInvariantWholeAndSplit()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // (a) Whole slanted polygon touching wall [-0.25,0.25]x[-10,10] ONLY at (0.25,4) outside band [-3.3,3.3].
            {
                Vector2 o = Vector2.zero;
                CreateBox("FullWallWhole", "Solid", o, new Vector2(0.5f, 20f));
                CreatePolygon("SlantWhole", "Solid", o, new[]
                {
                    new Vector2(0.3125f, 2f), new Vector2(1f, 2f), new Vector2(1f, 4f), new Vector2(0.25f, 4f)
                });
                var body = CreatePlayerBody(o + new Vector2(-3f, 2f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 2f), o + new Vector2(3f, -2f), solid, air, expected: true, "Whole slanted polygon touching wall outside band");
            }

            // (b) Same slanted polygon split horizontally at y=3.5 -> identical ThroughWall result.
            {
                Vector2 o = new Vector2(80f, 0f);
                CreateBox("FullWallSplit", "Solid", o, new Vector2(0.5f, 20f));
                CreatePolygon("SlantBot", "Solid", o, new[]
                {
                    new Vector2(0.3125f, 2f), new Vector2(1f, 2f), new Vector2(1f, 3.5f), new Vector2(0.265625f, 3.5f)
                });
                CreatePolygon("SlantTop", "Solid", o, new[]
                {
                    new Vector2(0.265625f, 3.5f), new Vector2(1f, 3.5f), new Vector2(1f, 4f), new Vector2(0.25f, 4f)
                });
                var body = CreatePlayerBody(o + new Vector2(-3f, 2f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 2f), o + new Vector2(3f, -2f), solid, air, expected: true, "Split slanted polygon touching wall outside band");
            }
        }


        [Test]
        public void TryResolve_UnboundedHighestCentreY_AllowsHighUpwardTeleportAndRejectsNaNOrNegInfinity()
        {
            Vector2 o = TestOrigin + new Vector2(0f, 1500f);
            CreateBox("Ground", "Solid", o + new Vector2(0f, -1f), new Vector2(24f, 2f));
            var body = CreatePlayerBody(o + new Vector2(0f, 1.32f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            var highTarget = o + new Vector2(4f, 8.5f);
            var unbounded = new TeleportLandingQuery2D(
                targetPosition: highTarget,
                preferredOffset: Vector2.zero,
                maximumDistance: 12f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                nonExemptTerrainMask: AirLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in unbounded, out var okRes), Is.True,
                $"PositiveInfinity ceiling should allow unconstrained upward teleport, got {okRes.Failure}");
            Assert.That(okRes.RootPosition.y, Is.EqualTo(highTarget.y).Within(0.05f));

            var nanQuery = new TeleportLandingQuery2D(
                targetPosition: highTarget,
                preferredOffset: Vector2.zero,
                maximumDistance: 12f,
                clearance: 0.02f,
                highestCentreY: float.NaN,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in nanQuery, out var nanRes), Is.False);
            Assert.That(nanRes.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidInput));

            var negInfQuery = new TeleportLandingQuery2D(
                targetPosition: highTarget,
                preferredOffset: Vector2.zero,
                maximumDistance: 12f,
                clearance: 0.02f,
                highestCentreY: float.NegativeInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in negInfQuery, out var negRes), Is.False);
            Assert.That(negRes.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidInput));
        }

        [Test]
        public void TryResolve_AllowMirroredHorizontalSideFalse_RestrictsStrictlyToPrimarySide()
        {
            Vector2 o = TestOrigin + new Vector2(0f, 1600f);
            CreateBox("Ground", "Solid", o + new Vector2(0f, -1f), new Vector2(30f, 2f));
            // Solid wall extending from x = 0.5..11.7 leaves clearance max centre x = 0.03 < target.x (0.2),
            // blocking the entire +X half-plane while the -X mirrored side at x = -2 is completely open.
            CreateBox("RightWall", "Solid", o + new Vector2(6.1f, 4f), new Vector2(11.2f, 10f));
            var body = CreatePlayerBody(o + new Vector2(-5f, 1.32f), new Vector2(0.8f, 2.5f), 0.05f);
            Physics2D.SyncTransforms();

            Vector2 target = o + new Vector2(0.2f, 1.32f);
            var mirroredAllowed = new TeleportLandingQuery2D(
                targetPosition: target,
                preferredOffset: new Vector2(1.5f, 0f),
                maximumDistance: 4f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                allowMirroredHorizontalSide: true);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in mirroredAllowed, out var mirrorRes), Is.True,
                "With mirroring enabled, solver should fall back to the open -X side.");
            Assert.That(mirrorRes.RootPosition.x, Is.LessThan(target.x));

            var primaryOnly = new TeleportLandingQuery2D(
                targetPosition: target,
                preferredOffset: new Vector2(1.5f, 0f),
                maximumDistance: 4f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                allowMirroredHorizontalSide: false);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in primaryOnly, out _), Is.False,
                "With allowMirroredHorizontalSide=false, solver must not flip to the opposite side.");
        }

        [Test]
        public void TryResolveAndSet_CommitsResolvedXYAndPreservesZ()
        {
            Vector2 o = TestOrigin + new Vector2(0f, 1700f);
            CreateBox("Ground", "Solid", o + new Vector2(0f, -1f), new Vector2(30f, 2f));
            var body = CreatePlayerBody(o + new Vector2(-4f, 1.32f), new Vector2(0.8f, 2.5f), 0.05f);
            body.transform.position = new Vector3(body.transform.position.x, body.transform.position.y, -3.5f);
            Physics2D.SyncTransforms();

            Vector2 target = o + new Vector2(3f, 1.32f);
            var q = new TeleportLandingQuery2D(
                targetPosition: target,
                preferredOffset: new Vector2(-1.2f, 0f),
                maximumDistance: 6f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);

            Assert.That(TeleportLandingModel2D.TryResolveAndSet(body.transform, body, in q, out var res), Is.True,
                $"TryResolveAndSet failed: {res.Failure}");
            Assert.That((Vector2)body.transform.position, Is.EqualTo(res.RootPosition).Using(UnityEngine.TestTools.Utils.Vector2EqualityComparer.Instance));
            Assert.That(body.transform.position.z, Is.EqualTo(-3.5f).Within(1e-5f));
        }

        [Test]
        public void AstraR1_F1_DiagonalAndVerticalHorizontalPinch_RejectsSub2mmAndAllowsAbove2mm()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            // (a) Diagonal traversal across R3_I5 1.40mm rounded-corner pinch must reject in both directions;
            // 7.57mm clear corridor must allow diagonally in both directions.
            var diagCases = new (float innerY, bool expected, string label)[]
            {
                (0.630f, false, "1.40mm offset rounded-corner pinch (diagonal)"),
                (0.645f, true,  "7.57mm clear rounded-corner corridor (diagonal)")
            };
            for (int i = 0; i < diagCases.Length; i++)
            {
                var c = diagCases[i];
                Vector2 o = new Vector2(i * 60f, 300f);
                float h = 2f - c.innerY;
                float cy = 0.5f * (2f + c.innerY);
                CreateBox($"DiagLL_{i}", "Solid", o + new Vector2(-0.938f, -cy), new Vector2(1f, h));
                CreateBox($"DiagUR_{i}", "Solid", o + new Vector2(0.938f, cy), new Vector2(1f, h));
                var body = CreatePlayerBody(o + new Vector2(-0.5f, 3f), new Vector2(0.75f, 1.25f), 0.0625f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-0.5f, 3f), o + new Vector2(0.5f, -3f), solid, air, c.expected, c.label);
                var q = MakeQuery(o + new Vector2(0.5f, -3f), Vector2.zero, float.PositiveInfinity, solid, air);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out _), Is.EqualTo(c.expected), c.label);
            }

            // (b) Pure vertical pinch where left circle's global MaxX slightly exceeds x=0 at y=-0.05 (0.751mm neck at y=0).
            {
                Vector2 o = new Vector2(200f, 300f);
                CreateCircle("LeftBulgeCircle", "Solid", o + new Vector2(-0.999f, -0.05f), 0.5f);
                CreateBox("RightWallBox", "Solid", o + new Vector2(1.0005f, 0f), new Vector2(1f, 2f));
                var circleGo = new GameObject("CircleBody");
                circleGo.layer = ActorLayer;
                circleGo.transform.position = o;
                var body = circleGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(circleGo);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o, o + new Vector2(0f, 3f), solid, air, expected: false, "Vertical non-extremum 0.751mm pinch");
            }
        }

        [Test]
        public void AstraR1_F2_EquidistantSeparatingCircles_VerdictInvariantToInputOrder()
        {
            LayerMask solid = SolidLayerMask;
            bool[] verdicts = new bool[2];
            TeleportLandingFailure2D[] failures = new TeleportLandingFailure2D[2];
            Vector2[] landings = new Vector2[2];

            for (int order = 0; order < 2; order++)
            {
                Vector2 o = TestOrigin + new Vector2(order * 80f, 1900f);
                if (order == 0)
                {
                    CreateCircle("TopCircle", "Solid", o + new Vector2(2f, 0.5f), 1.5f);
                    CreateCircle("BotCircle", "Solid", o + new Vector2(2f, -0.5f), 0.75f);
                }
                else
                {
                    CreateCircle("BotCircle", "Solid", o + new Vector2(2f, -0.5f), 0.75f);
                    CreateCircle("TopCircle", "Solid", o + new Vector2(2f, 0.5f), 1.5f);
                }

                var bodyGo = new GameObject($"CircBody_{order}");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-2f, 1f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o,
                    preferredOffset: new Vector2(3.5f, 0f),
                    maximumDistance: 4f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: solid,
                    solidTerrainMask: solid,
                    allowMirroredHorizontalSide: false);
                verdicts[order] = TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res);
                failures[order] = res.Failure;
                landings[order] = res.RootPosition - o;
            }

            Assert.That(verdicts[0], Is.EqualTo(verdicts[1]), "Verdict must be invariant to equidistant obstacle input order.");
            Assert.That(failures[0], Is.EqualTo(failures[1]));
            Assert.That(landings[0].x, Is.EqualTo(landings[1].x).Within(1e-3f));
            Assert.That(landings[0].y, Is.EqualTo(landings[1].y).Within(1e-3f));
        }

        [Test]
        public void AstraR1_F3_NonExemptTerrainTrigger_BlocksConsistentAcrossResolveSetAndReachability()
        {
            Vector2 o = TestOrigin + new Vector2(0f, 2000f);
            var triggerWall = CreateBox("NonExemptTriggerWall", "Air", o, new Vector2(1f, 20f));
            triggerWall.isTrigger = true;
            var body = CreatePlayerBody(o + new Vector2(-3f, 0f), Vector2.one, 0f);
            Physics2D.SyncTransforms();

            Assert.That(TeleportLandingModel2D.IsSymmetricMonotoneReachable(
                body.transform, body, o + new Vector2(-3f, 0f), o + new Vector2(3f, 0f),
                SolidLayerMask, AirLayerMask), Is.False);

            var qCross = new TeleportLandingQuery2D(
                targetPosition: o + new Vector2(3f, 0f),
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                nonExemptTerrainMask: AirLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qCross, out _), Is.False,
                "Trigger collider on NonExemptTerrainMask must block TryResolve even with default TriggerBlockingMask.");
            Assert.That(TeleportLandingModel2D.TryResolveAndSet(body.transform, body, in qCross, out _), Is.False);

            var qInside = new TeleportLandingQuery2D(
                targetPosition: o,
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                nonExemptTerrainMask: AirLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qInside, out var insideRes), Is.False);
            Assert.That(insideRes.Failure, Is.EqualTo(TeleportLandingFailure2D.NoPlacement));
        }

        [Test]
        public void AstraR1_F4_LargeClearance_BroadPhaseCoversObstaclesBeyondDefaultPadding()
        {
            Vector2 o = TestOrigin + new Vector2(0f, 2100f);
            CreateBox("FarObstacle", "Solid", o + new Vector2(2.75f, 0f), new Vector2(1f, 4f));
            var body = CreatePlayerBody(o + new Vector2(-3f, 0f), Vector2.one, 0f);
            Physics2D.SyncTransforms();

            var q = new TeleportLandingQuery2D(
                targetPosition: o,
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 2.0f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False,
                $"Obstacle at clearance 1.75 < 2.0 must be detected by broad-phase; got {res.RootPosition}");
            Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.NoPlacement));
        }

        [Test]
        public void AstraR1_F5_LargeCoordinatesFloatQuantization_NeverReturnsOverlappingVector2()
        {
            Vector2 o = new Vector2(65536f, 0f);
            CreateCircle("StaticCircle", "Solid", o + new Vector2(-1f, 0f), 0.5f);
            var bodyGo = new GameObject("LargeCoordBody");
            bodyGo.layer = ActorLayer;
            bodyGo.transform.position = o + new Vector2(3f, 0f);
            var body = bodyGo.AddComponent<CircleCollider2D>();
            body.radius = 0.502f;
            createdObjects.Add(bodyGo);
            Physics2D.SyncTransforms();

            var q = new TeleportLandingQuery2D(
                targetPosition: o,
                preferredOffset: Vector2.zero,
                maximumDistance: 1f,
                clearance: 0.001f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolveAndSet(body.transform, body, in q, out var res), Is.True,
                $"Expected float32-quantized safe landing at large coordinates, got {res.Failure}");
            float centerDist = Vector2.Distance(res.RootPosition, o + new Vector2(-1f, 0f));
            Assert.That(centerDist, Is.GreaterThanOrEqualTo(1.002f + 0.0005f),
                $"Quantized Vector2 {res.RootPosition} must not re-penetrate circle (dist={centerDist:F6})");
        }

        [Test]
        public void AstraR1_F6_EdgeBodyShapes_PreserveCavityAndHandle64VerticesSafely()
        {
            // (a) U-shaped EdgeCollider2D body does NOT falsely convex-hull its open interior cavity.
            {
                Vector2 o = TestOrigin + new Vector2(0f, 2200f);
                CreateBox("InteriorBox", "Solid", o, new Vector2(0.3f, 0.3f));
                var edgeGo = new GameObject("UShapeEdgeBody");
                edgeGo.layer = ActorLayer;
                edgeGo.transform.position = o;
                var edge = edgeGo.AddComponent<EdgeCollider2D>();
                edge.points = new[] { new Vector2(-1f, 1f), new Vector2(-1f, -1f), new Vector2(1f, -1f), new Vector2(1f, 1f) };
                createdObjects.Add(edgeGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 0.2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(edge.transform, edge, in q, out var res), Is.True,
                    $"U-shaped EdgeCollider2D cavity should not trigger false InvalidStartPenetration; got {res.Failure}");
            }

            // (b) 64-vertex strictly convex PolygonCollider2D / EdgeCollider2D never throws IndexOutOfRangeException.
            {
                Vector2 o = TestOrigin + new Vector2(60f, 2200f);
                var polyGo = new GameObject("Poly64Body");
                polyGo.layer = ActorLayer;
                polyGo.transform.position = o;
                var edge = polyGo.AddComponent<EdgeCollider2D>();
                var pts = new Vector2[64];
                for (int k = 0; k < 64; k++)
                {
                    float ang = 2f * Mathf.PI * k / 64f;
                    pts[k] = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
                }
                edge.points = pts;
                createdObjects.Add(polyGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(3f, 0f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.DoesNotThrow(() => TeleportLandingModel2D.TryResolve(edge.transform, edge, in q, out _));
            }
        }

        [Test]
        public void AstraR1_F7_BoundaryCyclicRotation257EdgesAndOverflow513Edges()
        {
            // (a) 257-edge boundary must yield identical verdict regardless of path start rotation.
            bool[] verdicts = new bool[2];
            for (int rot = 0; rot < 2; rot++)
            {
                Vector2 o = TestOrigin + new Vector2(rot * 40f, 2300f);
                CreateBox($"Obs_{rot}", "Solid", o + new Vector2(1f, 0.9f), new Vector2(0.2f, 0.4f));
                var bndGo = new GameObject($"Boundary257_{rot}");
                bndGo.transform.position = o;
                var bnd = bndGo.AddComponent<PolygonCollider2D>();
                var pts = new Vector2[257];
                pts[0] = new Vector2(3f, 3f);
                for (int i = 0; i < 255; i++)
                    pts[1 + i] = new Vector2(-3f - 0.04f * (i % 2), 3f - 6f * i / 254f);
                pts[256] = new Vector2(3f, -3f);
                if (rot == 1)
                {
                    var rotated = new Vector2[257];
                    Array.Copy(pts, 1, rotated, 0, 256);
                    rotated[256] = pts[0];
                    pts = rotated;
                }
                bnd.SetPath(0, pts);
                bnd.enabled = false;
                createdObjects.Add(bndGo);

                var body = CreatePlayerBody(o + new Vector2(-1f, 0f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(2.8f, 0f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    boundary: bnd);
                verdicts[rot] = TeleportLandingModel2D.TryResolve(body.transform, body, in q, out _);
            }
            Assert.That(verdicts[0], Is.EqualTo(verdicts[1]), "257-edge boundary rotation must not change verdict.");

            // (b) 513-edge boundary exceeds MaxBoundaryEdges=512 and must fail closed with GeometryOverflow.
            {
                Vector2 o = TestOrigin + new Vector2(120f, 2300f);
                var bndGo = new GameObject("Boundary513");
                bndGo.transform.position = o;
                var bnd = bndGo.AddComponent<PolygonCollider2D>();
                var pts = new Vector2[513];
                for (int i = 0; i < 513; i++)
                {
                    float ang = 2f * Mathf.PI * i / 513f;
                    pts[i] = new Vector2(Mathf.Cos(ang) * 10f, Mathf.Sin(ang) * 10f);
                }
                bnd.SetPath(0, pts);
                bnd.enabled = false;
                createdObjects.Add(bndGo);
                var body = CreatePlayerBody(o, Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(2f, 0f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    boundary: bnd);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.GeometryOverflow));
                Assert.That(res.BudgetExhausted, Is.True);
            }
        }

        [Test]
        public void AstraR1_F8_SlantedFullHeightWall_WholeAndHorizontalSplitAgree()
        {
            LayerMask solid = SolidLayerMask;
            LayerMask air = AirLayerMask;

            bool[] results = new bool[2];
            for (int mode = 0; mode < 2; mode++)
            {
                Vector2 o = TestOrigin + new Vector2(mode * 80f, 2400f);
                if (mode == 0)
                {
                    CreatePolygon("SlantedWallWhole", "Solid", o, new[]
                    {
                        new Vector2(-0.35f, -10f), new Vector2(0.15f, -10f),
                        new Vector2(0.35f, 10f), new Vector2(-0.15f, 10f)
                    });
                }
                else
                {
                    CreatePolygon("SlantedWallBot", "Solid", o, new[]
                    {
                        new Vector2(-0.35f, -10f), new Vector2(0.15f, -10f),
                        new Vector2(0.25f, 0f), new Vector2(-0.25f, 0f)
                    });
                    CreatePolygon("SlantedWallTop", "Solid", o, new[]
                    {
                        new Vector2(-0.25f, 0f), new Vector2(0.25f, 0f),
                        new Vector2(0.35f, 10f), new Vector2(-0.15f, 10f)
                    });
                }

                var body = CreatePlayerBody(o + new Vector2(-3f, 2f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();
                results[mode] = TeleportLandingModel2D.IsSymmetricMonotoneReachable(
                    body.transform, body, o + new Vector2(-3f, 2f), o + new Vector2(3f, -2f), solid, air);
            }

            Assert.That(results[0], Is.EqualTo(results[1]), "Whole and split gently slanted wall must agree on ThroughWall.");
            Assert.That(results[0], Is.True);
        }

        [Test]
        public void AstraR1_F9_F10_F11_MinorGuards_StrictZeroMaxDist_TinyOffset_InvalidReachabilityInputs()
        {
            Vector2 o = TestOrigin + new Vector2(0f, 2500f);
            var body = CreatePlayerBody(o, Vector2.one, 0f);
            var unrelatedGo = new GameObject("UnrelatedRoot");
            createdObjects.Add(unrelatedGo);
            Physics2D.SyncTransforms();

            // F10: MaximumDistance = 0 must reject a 3mm vertical clamp shift.
            var qZero = new TeleportLandingQuery2D(
                targetPosition: o,
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 0.02f,
                highestCentreY: o.y - 0.003f,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qZero, out _), Is.False,
                "MaximumDistance=0 must not allow a 3mm shift.");

            // F11: Non-finite endpoints and unrelated root must return false safely.
            Assert.That(TeleportLandingModel2D.IsSymmetricMonotoneReachable(
                body.transform, body, new Vector2(float.NaN, 0f), o + new Vector2(3f, 0f), SolidLayerMask), Is.False);
            Assert.That(TeleportLandingModel2D.IsSymmetricMonotoneReachable(
                body.transform, body, o, new Vector2(float.PositiveInfinity, 0f), SolidLayerMask), Is.False);
            Assert.That(TeleportLandingModel2D.IsSymmetricMonotoneReachable(
                unrelatedGo.transform, body, o, o + new Vector2(3f, 0f), SolidLayerMask), Is.False);

            // F9: Tiny non-zero offset with AllowMirroredHorizontalSide=false establishes strict primary half-plane.
            CreateBox("TinyOffsetWall", "Solid", o + new Vector2(6.1f, 0f), new Vector2(11.2f, 10f));
            Physics2D.SyncTransforms();
            var qTiny = new TeleportLandingQuery2D(
                targetPosition: o + new Vector2(0.2f, 0f),
                preferredOffset: new Vector2(1e-6f, 0f),
                maximumDistance: 4f,
                clearance: 0.02f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask,
                allowMirroredHorizontalSide: false);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qTiny, out _), Is.False,
                "Tiny positive offset with mirroring disabled must still enforce x >= target.x.");
        }

        [Test]
        public void AstraR2_F1_DiagonalPinch150mmBlocked_And210mmControlPasses()
        {
            // (a) 1.50mm horizontal neck between offset circles (-1.0003,-0.03) and (1.0003,0.03):
            //     diagonal AND vertical traversals must both fail symmetrically.
            {
                Vector2 o = new Vector2(0f, 350f);
                CreateCircle("PinchLeft", "Solid", o + new Vector2(-1.0003f, -0.03f), 0.5f);
                CreateCircle("PinchRight", "Solid", o + new Vector2(1.0003f, 0.03f), 0.5f);

                var bodyGo = new GameObject("DiagPinchBody");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-0.06f, 2f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-0.06f, 2f), o + new Vector2(0.06f, -2f),
                    SolidLayerMask, default, expected: false, "Diagonal 1.50mm horizontal pinch");
                AssertSymmetricResult(body, o + new Vector2(0f, 2f), o + new Vector2(0f, -2f),
                    SolidLayerMask, default, expected: false, "Vertical 1.50mm horizontal pinch");

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0.06f, -2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out _), Is.False,
                    "TryResolve must reject diagonal traversal through 1.50mm pinch.");
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(body.transform, body, in q, out _), Is.False,
                    "TryResolveAndSet must reject diagonal traversal through 1.50mm pinch.");
            }

            // (b) 2.10mm control (circles at +-1.0006): diagonal and vertical must both pass symmetrically.
            {
                Vector2 o = new Vector2(40f, 350f);
                CreateCircle("WideLeft", "Solid", o + new Vector2(-1.0006f, -0.03f), 0.5f);
                CreateCircle("WideRight", "Solid", o + new Vector2(1.0006f, 0.03f), 0.5f);

                var bodyGo = new GameObject("DiagWideBody");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-0.06f, 2f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-0.06f, 2f), o + new Vector2(0.06f, -2f),
                    SolidLayerMask, default, expected: true, "Diagonal 2.10mm wide corridor control");
                AssertSymmetricResult(body, o + new Vector2(0f, 2f), o + new Vector2(0f, -2f),
                    SolidLayerMask, default, expected: true, "Vertical 2.10mm wide corridor control");

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0.06f, -2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"2.10mm diagonal corridor control must succeed, got {res.Failure}");
            }
        }

        [Test]
        public void AstraR2_F1Minor_HorizontalPinchAboveMotionHeight_NotTreatedAsRealCeiling()
        {
            Vector2 o = new Vector2(0f, 400f);
            CreateBox("GroundNearPinch", "Solid", o + new Vector2(0f, -1.0012f), new Vector2(10f, 1f));
            for (int side = -1; side <= 1; side += 2)
            {
                float s = side;
                CreatePolygon($"SlantWall_{side}", "Solid", o, new[]
                {
                    new Vector2(s * 1.2515f, -0.5f),
                    new Vector2(s * 3f, -0.5f),
                    new Vector2(s * 3f, 0.5016f),
                    new Vector2(s * 0.5003f, 0.5016f)
                });
            }

            var body = CreatePlayerBody(o + new Vector2(0f, -0.00015f), Vector2.one, 0f);
            Physics2D.SyncTransforms();

            AssertSymmetricResult(body, o + new Vector2(0f, -0.00015f), o,
                SolidLayerMask, default, expected: true, "Short vertical move below higher horizontal pinch");

            var q = new TeleportLandingQuery2D(
                targetPosition: o,
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 0.001f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);
            Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                $"Legal short correction near floor must not be rejected by higher synthetic pinch, got {res.Failure}");
        }

        [Test]
        public void AstraR2_F5_ChildColliderLargeCoordinateQuantization_PreservesClearanceAndNoOverlap()
        {
            float[] radii = { 0.502f, 0.4995f };
            for (int ri = 0; ri < radii.Length; ri++)
            {
                float yOff = ri * 40f;
                var obs = CreateCircle($"LargeCoordObs_{ri}", "Solid", new Vector2(65535f, yOff), 0.5f);

                var rootGo = new GameObject($"ChildRoot_{ri}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65535.875f, yOff + 3f, 0f);
                var childGo = new GameObject($"ChildBody_{ri}");
                childGo.layer = ActorLayer;
                childGo.transform.SetParent(rootGo.transform, false);
                childGo.transform.localPosition = new Vector3(0.003f, 0f, 0f);
                var body = childGo.AddComponent<CircleCollider2D>();
                body.radius = radii[ri];
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65536f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);

                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var resolveRes), Is.True,
                    $"radius={radii[ri]}: TryResolve should pick safe +1 ULP neighbor, got {resolveRes.Failure}");
                Assert.That(resolveRes.RootPosition.x, Is.GreaterThan(65536f),
                    $"radius={radii[ri]}: must reject unsafe (65536, y) where child offset rounds to 0.");

                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var commitRes), Is.True,
                    $"radius={radii[ri]}: TryResolveAndSet must commit safe neighbor, got {commitRes.Failure}");
                var sep = body.Distance(obs);
                Assert.That(sep.isValid && !sep.isOverlapped, Is.True,
                    $"radius={radii[ri]}: live body must not overlap obstacle after commit.");
                Assert.That(sep.distance, Is.GreaterThanOrEqualTo(0.001f - 1e-4f),
                    $"radius={radii[ri]}: live clearance after commit must honor 0.001f (actual={sep.distance:F6}).");

                // Re-solving with MaximumDistance=0 at the committed root must remain valid (self-consistent!).
                var qLock = new TeleportLandingQuery2D(
                    targetPosition: commitRes.RootPosition,
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qLock, out var lockRes), Is.True,
                    $"radius={radii[ri]}: re-solving at committed root {commitRes.RootPosition} failed with {lockRes.Failure}");
            }
        }

        [Test]
        public void AstraR2_F6_OpenEdgeChainWithAdjacentFlags_NeverSynthesizesClosingSegment()
        {
            Vector2[] uPts =
            {
                new Vector2(-1f, 1f), new Vector2(-1f, -1f),
                new Vector2(1f, -1f), new Vector2(1f, 1f)
            };

            // (a) U-shaped EdgeCollider2D BODY with both adjacent flags toggled.
            int[] bodyFeatures = new int[2];
            for (int adj = 0; adj < 2; adj++)
            {
                Vector2 o = TestOrigin + new Vector2(adj * 40f, 2600f);
                CreateBox($"UOpenBox_{adj}", "Solid", o + new Vector2(0f, 1f), new Vector2(0.3f, 0.3f));
                var edgeGo = new GameObject($"UAdjBody_{adj}");
                edgeGo.layer = ActorLayer;
                edgeGo.transform.position = o;
                var edge = edgeGo.AddComponent<EdgeCollider2D>();
                edge.points = uPts;
                edge.useAdjacentStartPoint = adj == 1;
                edge.useAdjacentEndPoint = adj == 1;
                edge.adjacentStartPoint = new Vector2(-2f, 1f);
                edge.adjacentEndPoint = new Vector2(2f, 1f);
                createdObjects.Add(edgeGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 0.2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(edge.transform, edge, in q, out var res), Is.True,
                    $"Open U-shape body with adj={adj} must not synthesize phantom closing segment, got {res.Failure}");
                bodyFeatures[adj] = res.GeometryFeatures;
            }
            Assert.That(bodyFeatures[1], Is.EqualTo(bodyFeatures[0]),
                "Toggling EdgeCollider2D adjacent ghost vertices must not add extra C-space primitives.");

            // (b) U-shaped EdgeCollider2D OBSTACLE with both adjacent flags toggled vs explicit closed loop control.
            int[] obsFeatures = new int[2];
            for (int adj = 0; adj < 2; adj++)
            {
                Vector2 o = TestOrigin + new Vector2(adj * 40f, 2650f);
                var wallGo = new GameObject($"UAdjWall_{adj}");
                wallGo.layer = SolidLayer;
                wallGo.transform.position = o;
                var wall = wallGo.AddComponent<EdgeCollider2D>();
                wall.points = uPts;
                wall.useAdjacentStartPoint = adj == 1;
                wall.useAdjacentEndPoint = adj == 1;
                wall.adjacentStartPoint = new Vector2(-2f, 1f);
                wall.adjacentEndPoint = new Vector2(2f, 1f);
                createdObjects.Add(wallGo);

                var body = CreatePlayerBody(o + new Vector2(0f, 1f), new Vector2(0.3f, 0.3f), 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 0.2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"Open U-shape obstacle with adj={adj} must keep opening clear, got {res.Failure}");
                obsFeatures[adj] = res.GeometryFeatures;
            }
            Assert.That(obsFeatures[1], Is.EqualTo(obsFeatures[0]),
                "Toggling obstacle EdgeCollider2D adjacent ghost vertices must not add extra C-space primitives.");

            // (c) Explicit closed loop repeating v[0] at v[vc-1] DOES close the top edge and blocks the opening.
            {
                Vector2 o = TestOrigin + new Vector2(120f, 2650f);
                CreateEdge("ExplicitClosedLoop", "Solid", o, 0f, new[]
                {
                    new Vector2(-1f, 1f), new Vector2(-1f, -1f),
                    new Vector2(1f, -1f), new Vector2(1f, 1f), new Vector2(-1f, 1f)
                });
                var body = CreatePlayerBody(o + new Vector2(0f, 1f), new Vector2(0.3f, 0.3f), 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 0.2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
            }
        }

        [Test]
        public void AstraR2_F8_SlantedSplitWallAtLargeCoordinates_OrderIndependent()
        {
            Vector2[] botQuad =
            {
                new Vector2(0.01f * -4f - 0.25f, -4f), new Vector2(0.01f * -4f + 0.25f, -4f),
                new Vector2(0.01f * -3f + 0.25f, -3f), new Vector2(0.01f * -3f - 0.25f, -3f)
            };
            Vector2[] topQuad =
            {
                new Vector2(0.01f * -3f - 0.25f, -3f), new Vector2(0.01f * -3f + 0.25f, -3f),
                new Vector2(0.01f * 10f + 0.25f, 10f), new Vector2(0.01f * 10f - 0.25f, 10f)
            };
            Vector2[] wholeQuad =
            {
                new Vector2(0.01f * -4f - 0.25f, -4f), new Vector2(0.01f * -4f + 0.25f, -4f),
                new Vector2(0.01f * 10f + 0.25f, 10f), new Vector2(0.01f * 10f - 0.25f, 10f)
            };

            for (int mode = 0; mode < 3; mode++)
            {
                Vector2 o = new Vector2(9000f + mode * 80f, 11400f);
                if (mode == 0)
                {
                    CreatePolygon("SlantedWhole", "Solid", o, wholeQuad);
                }
                else if (mode == 1)
                {
                    CreatePolygon("SlantedShortFirst", "Solid", o, botQuad);
                    CreatePolygon("SlantedLongSecond", "Solid", o, topQuad);
                }
                else
                {
                    CreatePolygon("SlantedLongFirst", "Solid", o, topQuad);
                    CreatePolygon("SlantedShortSecond", "Solid", o, botQuad);
                }

                var body = CreatePlayerBody(o + new Vector2(-3f, 2f), new Vector2(0.8f, 2.5f), 0.05f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-3f, 2f), o + new Vector2(3f, -2f),
                    SolidLayerMask, AirLayerMask, expected: true, $"Slanted wall large-coord mode={mode}");

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(3f, -2f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    nonExemptTerrainMask: AirLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"Slanted wall large-coord mode={mode}: TryResolve failed with {res.Failure}");
            }
        }

        [Test]
        public void AstraR2_F9_TinyPreferredOffsetStrictHalfPlane_NeverCrossesTargetX()
        {
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Vector2 o = new Vector2(sign * 40f, 450f);
                CreateCircle($"HalfPlaneObs_{sign}", "Solid", o + new Vector2(sign * 0.2f, 0.999894f), 0.5f);

                var bodyGo = new GameObject($"HalfPlaneBody_{sign}");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(0f, -2f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o,
                    preferredOffset: new Vector2(sign * 1e-6f, 0f),
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: false);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"sign={sign}: expected valid half-plane boundary landing, got {res.Failure}");
                Assert.That((res.RootPosition.x - o.x) * sign, Is.GreaterThanOrEqualTo(0f),
                    $"sign={sign}: returned root {res.RootPosition} crossed target.x={o.x}!");
            }
        }

        [Test]
        public void AstraR2_F13_ActorAvoidancePairwiseCap_FailsClosedAt4096()
        {
            // (a) 91 concentric dynamic circles => 4095 <= 4096 pairwise checks => succeeds cleanly.
            {
                Vector2 o = new Vector2(0f, 500f);
                for (int i = 0; i < 91; i++)
                    CreateCircle($"Dyn91_{i}", "DynamicBlocker", o, 0.5f);
                var bodyGo = new GameObject("DynCapBody91");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-3f, 0f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o,
                    preferredOffset: Vector2.zero,
                    maximumDistance: 2f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask | DynamicBlockerLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"91 concentric actors (4095 pairs) should succeed, got {res.Failure}");
                Assert.That(res.BudgetExhausted, Is.False);
            }

            // (b) 92 concentric dynamic circles => 4186 > 4096 pairwise checks => must fail closed with BudgetExhausted!
            for (int variant = 0; variant < 2; variant++)
            {
                Vector2 o = new Vector2(40f + variant * 40f, 500f);
                for (int i = 0; i < 92; i++)
                {
                    float r = variant == 0 ? 0.5f : 0.25f + 0.001f * i;
                    CreateCircle($"Dyn92_{variant}_{i}", "DynamicBlocker", o, r);
                }
                var bodyGo = new GameObject($"DynCapBody92_{variant}");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-3f, 0f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o,
                    preferredOffset: Vector2.zero,
                    maximumDistance: 2f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask | DynamicBlockerLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    maximumCandidatesPerSide: variant == 0 ? 96 : 512);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False,
                    $"variant={variant}: 92 concentric actors exceeding 4096 pairwise cap must fail closed.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted));
                Assert.That(res.BudgetExhausted, Is.True);
            }
        }

        [Test]
        public void AstraR3_F5_StaticChildBoxAcross65536Boundary_PreservesExactHalfExtentsAndClearance()
        {
            // Coarse (>65536) -> Fine (<65536) and Fine -> Coarse static BoxCollider2D on child transform.
            {
                var obs = CreateCircle("R3F5_Obs", "Solid", new Vector2(65534f, 0f), 0.498046875f);
                var rootGo = new GameObject("R3F5_Root");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65537.875f, 0f, 0f);
                var childGo = new GameObject("R3F5_Child");
                childGo.layer = ActorLayer;
                childGo.transform.SetParent(rootGo.transform, false);
                childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                var body = childGo.AddComponent<BoxCollider2D>();
                body.size = new Vector2(1.005859375f, 1f);
                body.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65534.875f, 0f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);

                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var resolveRes), Is.True,
                    $"Expected safe neighbor across 65536 boundary, got {resolveRes.Failure}");
                Assert.That(resolveRes.RootPosition.x, Is.GreaterThan(65534.875f),
                    $"Must reject penetrating (65534.875, 0) where static Box half-width expands to 0.50390625.");

                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var commitRes), Is.True,
                    $"TryResolveAndSet should commit safe neighbor, got {commitRes.Failure}");
                var liveShapes = new PhysicsShapeGroup2D(4, 16);
                Assert.That(body.GetShapes(liveShapes), Is.EqualTo(1));
                float liveMinX = float.PositiveInfinity;
                var bodyMat = liveShapes.localToWorldMatrix;
                var liveShape = liveShapes.GetShape(0);
                for (int vi = 0; vi < liveShape.vertexCount; vi++)
                {
                    float vx = bodyMat.MultiplyPoint3x4(liveShapes.GetShapeVertex(0, vi)).x - liveShape.radius;
                    if (vx < liveMinX) liveMinX = vx;
                }
                double liveGeomGap = liveMinX - (65534.0 + 0.498046875);
                Assert.That(liveGeomGap, Is.GreaterThanOrEqualTo(0.001 - 1e-4),
                    $"Committed static box live GetShapes gap must honor 0.001f clearance (gap={liveGeomGap:F6}).");

                var qLock = new TeleportLandingQuery2D(
                    targetPosition: commitRes.RootPosition,
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qLock, out var lockRes), Is.True,
                    $"Re-solving at committed static box root {commitRes.RootPosition} must remain valid, got {lockRes.Failure}");
            }
        }

        [Test]
        public void AstraR3_F5F9_ParentedRootQuantization_EnforcesStrictHalfPlaneAndZeroMaxDistance()
        {
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float yOff = (sign + 1) * 20f;
                var parentGo = new GameObject($"R3Parent_{sign}");
                parentGo.transform.position = new Vector3(-sign * 65536f, yOff, 0f);
                var rootGo = new GameObject($"R3Root_{sign}");
                rootGo.layer = ActorLayer;
                rootGo.transform.SetParent(parentGo.transform, false);
                rootGo.transform.position = new Vector3(sign * 2f, yOff, 0f);
                var body = rootGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(parentGo);
                Physics2D.SyncTransforms();

                Vector3 originalRootPos = rootGo.transform.position;
                Vector2 target = new Vector2(sign * 0.003f, yOff);

                // (a) MaximumDistance=0: unrepresentable under parent (-65536) must fail closed & restore pose.
                var qZero = new TeleportLandingQuery2D(
                    targetPosition: target,
                    preferredOffset: new Vector2(sign * 1e-6f, 0f),
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: false);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qZero, out _), Is.False,
                    $"sign={sign}: parent-quantized root at 0 violates both strict half-plane and MaximumDistance=0.");
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qZero, out _), Is.False);
                Assert.That(rootGo.transform.position, Is.EqualTo(originalRootPos));

                // (b) MaximumDistance=1: finds nearest representable parent-local ULP strictly on requested side.
                var qFlex = new TeleportLandingQuery2D(
                    targetPosition: target,
                    preferredOffset: new Vector2(sign * 1e-6f, 0f),
                    maximumDistance: 1f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: false);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qFlex, out var flexRes), Is.True,
                    $"sign={sign}: with MaximumDistance=1 should find representable parent-local ULP, got {flexRes.Failure}");
                Assert.That((rootGo.transform.position.x - target.x) * sign, Is.GreaterThanOrEqualTo(0f),
                    $"sign={sign}: committed root.position.x={rootGo.transform.position.x} crossed target.x={target.x}!");
                Assert.That(Mathf.Abs(rootGo.transform.position.x - flexRes.RootPosition.x), Is.LessThanOrEqualTo(1e-5f),
                    $"sign={sign}: reported RootPosition must equal actual committed root.position.");
            }
        }

        [Test]
        public void AstraR3_F1_CoplanarSegmentedFloor24Tiles_NeverGeneratesRedundantPinchOverflow()
        {
            int[] segmentCounts = { 1, 22, 24 };
            for (int si = 0; si < segmentCounts.Length; si++)
            {
                int count = segmentCounts[si];
                Vector2 o = new Vector2(0f, 600f + si * 30f);
                float totalW = 0.75f;
                float segW = totalW / count;
                for (int k = 0; k < count; k++)
                {
                    float cx = -0.375f + (k + 0.5f) * segW;
                    CreateBox($"CoplanarSeg_{count}_{k}", "Solid", o + new Vector2(cx, -1f), new Vector2(segW, 1f));
                }

                var body = CreatePlayerBody(o + new Vector2(-1.25f, 0f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(-1.25f, 0f), o + new Vector2(1.25f, 0f),
                    SolidLayerMask, default, expected: true, $"Coplanar floor count={count}");

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(1.25f, 0f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"Coplanar floor count={count} must succeed without BudgetExhausted, got {res.Failure}");
            }
        }

        [Test]
        public void AstraR3_M1_PointPinchJustAboveMotionBand_NeverBlocksDownwardEscape()
        {
            Vector2 o = new Vector2(0f, 700f);
            CreateBox("DiagLowerLeft", "Solid", o + new Vector2(-1f, -1f), Vector2.one);
            CreateBox("DiagUpperRight", "Solid", o + new Vector2(1.0019f, 1f), Vector2.one);
            var body = CreatePlayerBody(o + new Vector2(0.00095f, -0.00005f), Vector2.one, 0f);
            Physics2D.SyncTransforms();

            // Moving downward strictly below y=0 (-0.00005 -> -3) must pass symmetrically.
            AssertSymmetricResult(body, o + new Vector2(0.00095f, -0.00005f), o + new Vector2(0.00095f, -3f),
                SolidLayerMask, default, expected: true, "Escape 0.05mm below single-height corner pinch");
            // Crossing THROUGH y=0 (+0.5 -> -0.5) must still be blocked symmetrically!
            AssertSymmetricResult(body, o + new Vector2(0.00095f, 0.5f), o + new Vector2(0.00095f, -0.5f),
                SolidLayerMask, default, expected: false, "Crossing through single-height 1.9mm corner pinch");
        }

        [Test]
        public void AstraR3_M3_PrimarySideHardPairwiseOverflow_NeverMaskedByMirroredSide()
        {
            string[] layers = { "DynamicBlocker", "Solid" };
            for (int li = 0; li < layers.Length; li++)
            {
                Vector2 o = new Vector2(0f, 750f + li * 40f);
                for (int i = 0; i < 92; i++)
                    CreateCircle($"MirrorCap_{li}_{i}", layers[li], o + new Vector2(2f, 0f), 0.5f);

                var bodyGo = new GameObject($"MirrorCapBody_{li}");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-3f, 0f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                var qMirrored = new TeleportLandingQuery2D(
                    targetPosition: o,
                    preferredOffset: new Vector2(2f, 0f),
                    maximumDistance: 2f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask | DynamicBlockerLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: true);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qMirrored, out var res), Is.False,
                    $"layer={layers[li]}: primary hard pairwise overflow must fail closed even when mirrored side is open.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted));
                Assert.That(res.BudgetExhausted, Is.True);
            }
        }

        [Test]
        public void AstraAudit_I1_StaticChildBoxAcross65536Boundary_DoublePrecisionBoundaryClearance()
        {
            // Case A: static child Box (width 1.0068359375) across 65536 -> left edge 65534.49609375 violates boundary x=65534.5.
            // Case B: static child Box (width 1.005859375) -> left edge 65534.49609375 sits flush (0 clearance) on boundary x=65534.49609375.
            // Both must be rejected in BOTH TryResolve and TryResolveAndSet at MaximumDistance=0, and accept +1 ULP (65534.87890625) when flex allowed.
            float[] boxWidths = { 1.0068359375f, 1.005859375f };
            float[] boundaryMinXs = { -0.5f, -0.50390625f };

            for (int ci = 0; ci < boxWidths.Length; ci++)
            {
                float yOff = 820f + ci * 20f;
                var boundary = CreatePolygon($"AuditI1_Boundary_{ci}", "Air", new Vector2(65535f, yOff), new[]
                {
                    new Vector2(boundaryMinXs[ci], -2f),
                    new Vector2(5f, -2f),
                    new Vector2(5f, 2f),
                    new Vector2(boundaryMinXs[ci], 2f)
                });
                boundary.enabled = false;

                var rootGo = new GameObject($"AuditI1_Root_{ci}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65537.875f, yOff, 0f);
                var childGo = new GameObject($"AuditI1_Child_{ci}");
                childGo.layer = ActorLayer;
                childGo.transform.SetParent(rootGo.transform, false);
                childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                var body = childGo.AddComponent<BoxCollider2D>();
                body.size = new Vector2(boxWidths[ci], 1f);
                body.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var qZero = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65534.875f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    boundary: boundary);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qZero, out var resZero), Is.False,
                    $"Case {ci}: TryResolve must reject out-of-boundary / zero-clearance landing at 65534.875.");
                Assert.That(resZero.Failure, Is.EqualTo(TeleportLandingFailure2D.OutsideBoundary));
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qZero, out _), Is.False,
                    $"Case {ci}: TryResolveAndSet must also reject 65534.875.");

                var qFlex = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65534.875f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    boundary: boundary);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qFlex, out var resFlex), Is.True,
                    $"Case {ci}: TryResolve with flex must find safe interior neighbor, got {resFlex.Failure}");
                Assert.That(resFlex.RootPosition.x, Is.GreaterThan(65534.875f));
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qFlex, out var commitFlex), Is.True,
                    $"Case {ci}: TryResolveAndSet must commit safe interior neighbor, got {commitFlex.Failure}");
                Assert.That(rootGo.transform.position.x, Is.EqualTo(resFlex.RootPosition.x));
            }
        }

        [Test]
        public void AstraAudit_I2_StaticEdgeAndRigidbodyBoxAcross65536_RejectsPenetrationAndSelectsSafeUlp()
        {
            // Variant 0: static EdgeCollider2D on child; Variant 1: Rigidbody2D on root + Box on child; Variant 2: Rigidbody2D + Box on root.
            for (int variant = 0; variant < 3; variant++)
            {
                float yOff = 880f + variant * 20f;
                CreateCircle($"AuditI2_Obs_{variant}", "Solid", new Vector2(65534f, yOff), 0.498046875f);

                var rootGo = new GameObject($"AuditI2_Root_{variant}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(variant == 2 ? 65538f : 65537.875f, yOff, 0f);
                createdObjects.Add(rootGo);

                Collider2D body;
                if (variant == 0)
                {
                    var childGo = new GameObject("AuditI2_EdgeChild");
                    childGo.layer = ActorLayer;
                    childGo.transform.SetParent(rootGo.transform, false);
                    childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                    var edge = childGo.AddComponent<EdgeCollider2D>();
                    edge.edgeRadius = 0f;
                    float h = 0.5029296875f;
                    edge.points = new[]
                    {
                        new Vector2(-h, -0.5f),
                        new Vector2(-h, 0.5f),
                        new Vector2(h, 0.5f),
                        new Vector2(h, -0.5f)
                    };
                    body = edge;
                }
                else if (variant == 1)
                {
                    var rb = rootGo.AddComponent<Rigidbody2D>();
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    rb.simulated = true;
                    var childGo = new GameObject("AuditI2_RbBoxChild");
                    childGo.layer = ActorLayer;
                    childGo.transform.SetParent(rootGo.transform, false);
                    childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                    var box = childGo.AddComponent<BoxCollider2D>();
                    box.size = new Vector2(1.005859375f, 1f);
                    box.edgeRadius = 0f;
                    body = box;
                }
                else
                {
                    var rb = rootGo.AddComponent<Rigidbody2D>();
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    rb.simulated = true;
                    var box = rootGo.AddComponent<BoxCollider2D>();
                    box.size = new Vector2(1.005859375f, 1f);
                    box.edgeRadius = 0f;
                    body = box;
                }
                Physics2D.SyncTransforms();

                float targetX = variant == 2 ? 65535f : 65534.875f;
                var qZero = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(targetX, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qZero, out _), Is.False,
                    $"variant={variant}: TryResolve must reject penetrating targetX={targetX}.");

                var qFlex = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(targetX, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 1f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qFlex, out var resolveRes), Is.True,
                    $"variant={variant}: expected safe neighbor, got {resolveRes.Failure}");
                Assert.That(resolveRes.RootPosition.x, Is.GreaterThan(targetX),
                    $"variant={variant}: must step past penetrating {targetX}, got {resolveRes.RootPosition.x:R}");

                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qFlex, out var commitRes), Is.True,
                    $"variant={variant}: TryResolveAndSet must commit safe neighbor, got {commitRes.Failure}");
                var liveShapes = new PhysicsShapeGroup2D(8, 32);
                int sc = body.GetShapes(liveShapes);
                Assert.That(sc, Is.GreaterThan(0));
                float liveMinX = float.PositiveInfinity;
                Matrix4x4 bodyMat = liveShapes.localToWorldMatrix;
                for (int si = 0; si < sc; si++)
                {
                    PhysicsShape2D sh = liveShapes.GetShape(si);
                    for (int vi = 0; vi < sh.vertexCount; vi++)
                    {
                        float vx = bodyMat.MultiplyPoint3x4(liveShapes.GetShapeVertex(si, vi)).x - sh.radius;
                        if (vx < liveMinX) liveMinX = vx;
                    }
                }
                double liveGap = liveMinX - (65534.0 + 0.498046875);
                Assert.That(liveGap, Is.GreaterThanOrEqualTo(0.001 - 1e-4),
                    $"variant={variant}: committed live GetShapes gap must be >= 0.001 (got {liveGap:F6}).");
            }
        }

        [Test]
        public void AstraAudit_I3_MaximumDistanceZeroUnderParentQuantization_NeverAcceptsShiftedNeighbor()
        {
            for (int sign = -1; sign <= 1; sign += 2)
            {
                float yOff = 960f + (sign + 1) * 10f;
                var parentGo = new GameObject($"AuditI3_Parent_{sign}");
                parentGo.transform.position = new Vector3(-sign * 64f, yOff, 0f);
                var rootGo = new GameObject($"AuditI3_Root_{sign}");
                rootGo.layer = ActorLayer;
                rootGo.transform.SetParent(parentGo.transform, false);
                rootGo.transform.position = new Vector3(sign * 2f, yOff, 0f);
                var body = rootGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(parentGo);
                Physics2D.SyncTransforms();

                Vector3 origLocal = rootGo.transform.localPosition;
                float targetX = sign * (1f / 524288f);   // 2^-19
                float offsetX = sign * (1f / 1048576f);  // 2^-20 (exact float sum = 3 * 2^-20, shifts to 2^-17 under parent ±64)
                var qZero = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(targetX, yOff),
                    preferredOffset: new Vector2(offsetX, 0f),
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: false);

                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qZero, out _), Is.False,
                    $"sign={sign}: MaximumDistance=0 must reject parent-quantized shift (~4.77e-6).");
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qZero, out _), Is.False,
                    $"sign={sign}: TryResolveAndSet must also reject shifted coordinate.");
                Assert.That(rootGo.transform.localPosition, Is.EqualTo(origLocal));
            }

            // Scaled parent (1.5x) fixed-point idempotence: TryResolve root must match committed root bit-exact and respect half-plane.
            {
                float yOff = 1000f;
                var parentGo = new GameObject("AuditI3_ScaledParent");
                parentGo.transform.position = new Vector3(0f, yOff, 0f);
                parentGo.transform.localScale = new Vector3(1.5f, 1.5f, 1f);
                var rootGo = new GameObject("AuditI3_ScaledRoot");
                rootGo.layer = ActorLayer;
                rootGo.transform.SetParent(parentGo.transform, false);
                rootGo.transform.position = new Vector3(48f, yOff, 0f);
                var body = rootGo.AddComponent<CircleCollider2D>();
                body.radius = 0.25f;
                createdObjects.Add(parentGo);
                Physics2D.SyncTransforms();

                var qScaled = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(51.20000457763672f, yOff),
                    preferredOffset: new Vector2(-3.814697265625e-6f, 0f),
                    maximumDistance: 0.01f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: false);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qScaled, out var resScaled), Is.True,
                    $"Scaled parent query should resolve fixed-point negative-side root, got {resScaled.Failure}");
                Assert.That(rootGo.transform.position.x, Is.EqualTo(resScaled.RootPosition.x),
                    "Committed root.position.x under 1.5x parent must match resolved fixed-point RootPosition bit-exact.");
                Assert.That((double)rootGo.transform.position.x, Is.LessThanOrEqualTo((double)qScaled.TargetPosition.x),
                    "Committed root.position.x under 1.5x parent must never cross negative offset half-plane.");
            }
        }

        [Test]
        public void AstraAudit_I4_CommitRejectedUnderLargeCoordParent_PreservesExactLocalPosition()
        {
            for (int triggerCount = 63; triggerCount <= 64; triggerCount++)
            {
                float yOff = 1040f + (triggerCount - 63) * 20f;
                Vector2 targetPos = new Vector2(65540f, yOff);
                for (int i = 0; i < triggerCount; i++)
                {
                    var trg = CreateCircle($"AuditI4_Trg_{triggerCount}_{i}", "Solid", targetPos, 0.25f);
                    trg.isTrigger = true;
                }

                var parentGo = new GameObject($"AuditI4_Parent_{triggerCount}");
                parentGo.transform.position = new Vector3(65536f, yOff, 0f);
                var rootGo = new GameObject($"AuditI4_Root_{triggerCount}");
                rootGo.layer = ActorLayer;
                rootGo.transform.SetParent(parentGo.transform, false);
                rootGo.transform.localPosition = new Vector3(0.003f, 0f, 0f);
                var body = rootGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(parentGo);
                Physics2D.SyncTransforms();

                Vector3 expectedLocal = rootGo.transform.localPosition;
                Vector3 expectedWorld = rootGo.transform.position;

                var q = new TeleportLandingQuery2D(
                    targetPosition: targetPos,
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    triggerBlockingMask: default);

                bool committed = TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var res);
                if (triggerCount == 63)
                {
                    Assert.That(committed, Is.True, $"63 non-blocking triggers control should commit cleanly, got {res.Failure}");
                }
                else
                {
                    Assert.That(committed, Is.False, "64 non-blocking triggers at target must trigger CommitRejected.");
                    Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.CommitRejected));
                    Assert.That(rootGo.transform.localPosition, Is.EqualTo(expectedLocal),
                        $"CommitRejected rollback must preserve exact localPosition.x=0.003f, got {rootGo.transform.localPosition.x:R}.");
                    Assert.That(rootGo.transform.position, Is.EqualTo(expectedWorld));

                    // Verify shifting parent back to origin reveals original local offset intact.
                    parentGo.transform.position = new Vector3(0f, yOff, 0f);
                    Assert.That(rootGo.transform.position.x, Is.EqualTo(0.003f).Within(1e-7f),
                        "Moving parent to origin after CommitRejected rollback must preserve 0.003f local offset.");
                }
            }
        }

        [Test]
        public void AstraAudit_M1_StaticChildBoxFineToCoarseInwardRounding_AcceptedUnderZeroMaxDist()
        {
            float yOff = 1100f;
            CreateCircle("AuditM1_Obs", "Solid", new Vector2(65538f, yOff), 0.4951171875f);
            var rootGo = new GameObject("AuditM1_Root");
            rootGo.layer = ActorLayer;
            rootGo.transform.position = new Vector3(65534.875f, yOff, 0f);
            var childGo = new GameObject("AuditM1_Child");
            childGo.layer = ActorLayer;
            childGo.transform.SetParent(rootGo.transform, false);
            childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
            var body = childGo.AddComponent<BoxCollider2D>();
            body.size = new Vector2(1.005859375f, 1f);
            body.edgeRadius = 0f;
            createdObjects.Add(rootGo);
            Physics2D.SyncTransforms();

            var q = new TeleportLandingQuery2D(
                targetPosition: new Vector2(65536.875f, yOff),
                preferredOffset: Vector2.zero,
                maximumDistance: 0f,
                clearance: 0.001f,
                highestCentreY: float.PositiveInfinity,
                blockingMask: SolidLayerMask,
                solidTerrainMask: SolidLayerMask);

            Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var res), Is.True,
                $"Fine->coarse inward rounding with true 0.00488 clearance must be accepted at MaxDist=0, got {res.Failure}");
            Assert.That(res.RootPosition.x, Is.EqualTo(65536.875f));
            Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var commitRes), Is.True,
                $"TryResolveAndSet must also accept fine->coarse inward rounding landing, got {commitRes.Failure}");
            Assert.That(rootGo.transform.position.x, Is.EqualTo(65536.875f));
        }

        [Test]
        public void AstraAudit_M2_CircleAndCapsuleBodiesOver24CoplanarTiles_ZeroRedundantPinchOverflow()
        {
            int[] segmentCounts = { 1, 22, 24 };
            for (int shapeMode = 0; shapeMode < 2; shapeMode++)
            {
                for (int si = 0; si < segmentCounts.Length; si++)
                {
                    int count = segmentCounts[si];
                    Vector2 o = new Vector2(shapeMode * 60f, 1160f + si * 30f);
                    float totalW = 0.75f;
                    float segW = totalW / count;
                    for (int k = 0; k < count; k++)
                    {
                        float cx = -0.375f + (k + 0.5f) * segW;
                        CreateBox($"AuditM2_Seg_{shapeMode}_{count}_{k}", "Solid", o + new Vector2(cx, -1f), new Vector2(segW, 1f));
                    }

                    var bodyGo = new GameObject($"AuditM2_Body_{shapeMode}_{count}");
                    bodyGo.layer = ActorLayer;
                    bodyGo.transform.position = o + new Vector2(-1.25f, 2f);
                    Collider2D body;
                    if (shapeMode == 0)
                    {
                        var c = bodyGo.AddComponent<CircleCollider2D>();
                        c.radius = 0.5f;
                        body = c;
                    }
                    else
                    {
                        var cap = bodyGo.AddComponent<CapsuleCollider2D>();
                        cap.direction = CapsuleDirection2D.Vertical;
                        cap.size = new Vector2(0.6f, 1.0f);
                        body = cap;
                    }
                    createdObjects.Add(bodyGo);
                    Physics2D.SyncTransforms();

                    Vector2 a = o + new Vector2(-1.25f, 2f);
                    Vector2 b = o + new Vector2(2.25f, -0.4375f);
                    AssertSymmetricResult(body, a, b, SolidLayerMask, default, expected: true,
                        $"M2 shapeMode={shapeMode} tiles={count}");

                    var q = new TeleportLandingQuery2D(
                        targetPosition: o + new Vector2(-1.25f, -0.4375f),
                        preferredOffset: new Vector2(3.5f, 0f),
                        maximumDistance: 0f,
                        clearance: 0.02f,
                        highestCentreY: float.PositiveInfinity,
                        blockingMask: SolidLayerMask,
                        solidTerrainMask: SolidLayerMask,
                        allowMirroredHorizontalSide: true);
                    Assert.That(TeleportLandingModel2D.TryResolve(bodyGo.transform, body, in q, out var res), Is.True,
                        $"M2 shapeMode={shapeMode} tiles={count} must select primary side without pinch overflow, got {res.Failure}");
                    Assert.That(res.RootPosition.x, Is.EqualTo(b.x).Within(1e-4f));
                }
            }
        }

        [Test]
        public void AstraAudit_M3_DiagonalCornerPinchSubMicroGap_ConsistentAcrossDeltas()
        {
            float[] deltas = { 0f, 1f / 2097152f, 1f / 1048576f, 1f / 524288f }; // 0, 2^-21, 2^-20, 2^-19
            for (int di = 0; di < deltas.Length; di++)
            {
                float delta = deltas[di];
                // Keep y near 0 so 1f + 2^-21 and -0.00005f remain strictly distinct in float32.
                Vector2 o = new Vector2(di * 30f, 0f);
                CreateBox($"AuditM3_LL_{di}", "Solid", o + new Vector2(-1f, -1f), Vector2.one);
                CreateBox($"AuditM3_UR_{di}", "Solid", o + new Vector2(1.0019f, 1f + delta), Vector2.one);
                var body = CreatePlayerBody(o + new Vector2(0.00095f, 0.5f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                // Crossing through the 1.9mm diagonal pinch must be blocked symmetrically for ALL deltas including 2^-21!
                AssertSymmetricResult(body, o + new Vector2(0.00095f, 0.5f), o + new Vector2(0.00095f, -0.5f),
                    SolidLayerMask, default, expected: false, $"M3 crossing delta={delta:G9}");

                var qCross = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0.00095f, -0.5f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qCross, out _), Is.False,
                    $"M3 delta={delta:G9}: TryResolve must reject crossing through 1.9mm diagonal pinch.");

                // Downward escape strictly below the pinch must still pass symmetrically.
                AssertSymmetricResult(body, o + new Vector2(0.00095f, -0.00005f), o + new Vector2(0.00095f, -3f),
                    SolidLayerMask, default, expected: true, $"M3 escape delta={delta:G9}");
            }
        }

        [Test]
        public void AstraAudit_M4_PrimaryTraversalCapacityOverflow_NeverMaskedByMirroredSide()
        {
            int[] obsCounts = { 1, 70 };
            for (int ci = 0; ci < obsCounts.Length; ci++)
            {
                int count = obsCounts[ci];
                Vector2 o = new Vector2(ci * 60f, 1400f);
                for (int i = 0; i < count; i++)
                {
                    float cx = -1.6f + 0.008f * i;
                    float cy = 0.35f + 0.007f * (i % 10);
                    float r = 0.15f + 0.0012f * i;
                    CreateCircle($"AuditM4_Obs_{count}_{i}", "Solid", o + new Vector2(cx, cy), r);
                }

                var bodyGo = new GameObject($"AuditM4_Body_{count}");
                bodyGo.layer = ActorLayer;
                bodyGo.transform.position = o + new Vector2(-3f, 3.0f);
                var body = bodyGo.AddComponent<CircleCollider2D>();
                body.radius = 0.5f;
                createdObjects.Add(bodyGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, -0.2f),
                    preferredOffset: new Vector2(3f, 0f),
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: true);

                bool ok = TeleportLandingModel2D.TryResolve(bodyGo.transform, body, in q, out var res);
                if (count == 1)
                {
                    Assert.That(ok, Is.True, $"1-circle control must succeed on primary side, got {res.Failure}");
                    Assert.That(res.RootPosition.x, Is.EqualTo(o.x + 3f).Within(1e-4f));
                }
                else
                {
                    Assert.That(ok, Is.False,
                        $"Primary-side traversal event overflow (>2048 events) must fail closed even when mirrored side (-3,-0.2) is open, got {res.RootPosition}");
                    Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted));
                    Assert.That(res.BudgetExhausted, Is.True);
                }
            }
        }

        [Test]
        public void AstraAuditR2_01_ZeroWidthPinchWithContainedOrDuplicateWall_RemainsBlocked()
        {
            // (a) Vertical zero-width slit between (-1,0) and (1,0), with/without flush contained inner wall (-0.75,0) size (0.5,1) and duplicate wall (-1,0).
            for (int mode = 0; mode < 3; mode++)
            {
                Vector2 o = new Vector2(mode * 30f, 1520f);
                CreateBox($"R201_L_{mode}", "Solid", o + new Vector2(-1f, 0f), Vector2.one);
                CreateBox($"R201_R_{mode}", "Solid", o + new Vector2(1f, 0f), Vector2.one);
                if (mode == 1)
                    CreateBox("R201_Contained", "Solid", o + new Vector2(-0.75f, 0f), new Vector2(0.5f, 1f));
                else if (mode == 2)
                    CreateBox("R201_Dup", "Solid", o + new Vector2(-1f, 0f), Vector2.one);

                var body = CreatePlayerBody(o + new Vector2(0f, 3f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, o + new Vector2(0f, 3f), o + new Vector2(0f, -3f),
                    SolidLayerMask, default, expected: false, $"R2-01 vertical zero-width slit mode={mode}");

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, -3f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False,
                    $"R2-01 mode={mode}: zero-width slit must stay blocked regardless of contained/duplicate wall.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.TraversalBlocked));
            }

            // (b) Diagonal zero-width contact (-1,-1) & (1,1) with contained flush box (-0.75,-0.75) size (0.5,0.5) + 1.9mm/2.1mm control.
            {
                Vector2 o = new Vector2(120f, 1520f);
                CreateBox("R201_DiagL", "Solid", o + new Vector2(-1f, -1f), Vector2.one);
                CreateBox("R201_DiagR", "Solid", o + new Vector2(1f, 1f), Vector2.one);
                CreateBox("R201_DiagInner", "Solid", o + new Vector2(-0.75f, -0.75f), new Vector2(0.5f, 0.5f));
                var body = CreatePlayerBody(o + new Vector2(0f, 3f), Vector2.one, 0f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(0f, 3f), o + new Vector2(0f, -3f),
                    SolidLayerMask, default, expected: false, "R2-01 diagonal zero-width contact with contained box");
            }
            {
                // 2.1mm corridor with contained inner box MUST still pass.
                Vector2 o = new Vector2(150f, 1520f);
                CreateBox("R201_OpenL", "Solid", o + new Vector2(-1f, 0f), Vector2.one);
                CreateBox("R201_OpenR", "Solid", o + new Vector2(1.0021f, 0f), Vector2.one);
                CreateBox("R201_OpenInner", "Solid", o + new Vector2(-0.75f, 0f), new Vector2(0.5f, 1f));
                var body = CreatePlayerBody(o + new Vector2(0.00105f, 3f), Vector2.one, 0f);
                Physics2D.SyncTransforms();
                AssertSymmetricResult(body, o + new Vector2(0.00105f, 3f), o + new Vector2(0.00105f, -3f),
                    SolidLayerMask, default, expected: true, "R2-01 2.1mm open slit with contained box");
            }
        }

        [Test]
        public void AstraAuditR2_02_LiveStartSidePenetrationUnderFloat32Rounding_ReturnsInvalidStartPenetration()
        {
            // Variant 0: static child EdgeCollider2D; Variant 1: Rigidbody2D child BoxCollider2D.
            // Both start at x=65534.875 + 0.125 where float32 live left vertex rounds to 65534.49609375,
            // penetrating NonExemptTerrainMask circle (65534, y, r=0.49658203125) by -0.00048828125.
            for (int variant = 0; variant < 2; variant++)
            {
                float yOff = 1580f + variant * 20f;
                CreateCircle($"R202_Obs_{variant}", "Air", new Vector2(65534f, yOff), 0.49658203125f);

                var rootGo = new GameObject($"R202_Root_{variant}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65534.875f, yOff, 0f);
                createdObjects.Add(rootGo);

                Collider2D body;
                if (variant == 0)
                {
                    var childGo = new GameObject("R202_EdgeChild");
                    childGo.layer = ActorLayer;
                    childGo.transform.SetParent(rootGo.transform, false);
                    childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                    var edge = childGo.AddComponent<EdgeCollider2D>();
                    edge.edgeRadius = 0f;
                    float h = 0.502197265625f;
                    edge.points = new[]
                    {
                        new Vector2(-h, -0.5f),
                        new Vector2(-h, 0.5f),
                        new Vector2(h, 0.5f),
                        new Vector2(h, -0.5f)
                    };
                    body = edge;
                }
                else
                {
                    var rb = rootGo.AddComponent<Rigidbody2D>();
                    rb.bodyType = RigidbodyType2D.Kinematic;
                    rb.simulated = true;
                    var childGo = new GameObject("R202_RbBoxChild");
                    childGo.layer = ActorLayer;
                    childGo.transform.SetParent(rootGo.transform, false);
                    childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                    var box = childGo.AddComponent<BoxCollider2D>();
                    box.size = new Vector2(1.00439453125f, 1f);
                    box.edgeRadius = 0f;
                    body = box;
                }
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65537.875f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask | AirLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    nonExemptTerrainMask: AirLayerMask);

                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var res), Is.False,
                    $"R2-02 variant={variant}: live float32 start penetration must return InvalidStartPenetration.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var commitRes), Is.False);
                Assert.That(commitRes.Failure, Is.EqualTo(TeleportLandingFailure2D.InvalidStartPenetration));
            }
        }

        [Test]
        public void AstraAuditR2_03_ScaledAndFlippedRigidbody2D_NeverDoubleScalesGetShapesVertices()
        {
            // (a) 0.5x scaled Rigidbody2D Box (size=2.0087890625 -> baked half-width 0.502197265625) across 65536 -> must reject penetrating 65535.
            {
                float yOff = 1640f;
                CreateCircle("R203_ObsHalf", "Solid", new Vector2(65534f, yOff), 0.49658203125f);
                var rootGo = new GameObject("R203_RbHalf");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65538f, yOff, 0f);
                rootGo.transform.localScale = new Vector3(0.5f, 0.5f, 1f);
                var rb = rootGo.AddComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.simulated = true;
                var box = rootGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(2.0087890625f, 2f);
                box.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var qZero = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65535f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, box, in qZero, out _), Is.False,
                    "0.5x scaled Rigidbody2D Box must match live GetShapes penetration at x=65535 (no double 0.25x shrinking).");
            }

            // (b) 2.0x scaled Rigidbody2D Box (size=0.5 -> baked half-width 0.5) must accept clear landing 1.05u from wall (not false-reject as 2.0u box!).
            {
                float yOff = 1660f;
                CreateBox("R203_WallDouble", "Solid", new Vector2(2f, yOff), Vector2.one);
                var rootGo = new GameObject("R203_RbDouble");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(-2f, yOff, 0f);
                rootGo.transform.localScale = new Vector3(2f, 2f, 1f);
                var rb = rootGo.AddComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.simulated = true;
                var box = rootGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(0.5f, 0.5f);
                box.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(0.95f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, box, in q, out var res), Is.True,
                    $"2.0x scaled Rigidbody2D Box (effective width 1.0) at x=0.95 clear of wall [1.5,2.5] must succeed, got {res.Failure}");
            }

            // (c) Negative X scale (-1, 1, 1) Rigidbody2D Box with offset.x = +1 (world box sits at [-1.5, -0.5]) -> wall at +1 must NOT block x=0!
            {
                float yOff = 1680f;
                CreateBox("R203_WallNeg", "Solid", new Vector2(1f, yOff), Vector2.one);
                var rootGo = new GameObject("R203_RbNeg");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(-4f, yOff, 0f);
                rootGo.transform.localScale = new Vector3(-1f, 1f, 1f);
                var rb = rootGo.AddComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.simulated = true;
                var box = rootGo.AddComponent<BoxCollider2D>();
                box.size = Vector2.one;
                box.offset = new Vector2(1f, 0f);
                box.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(0f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, box, in q, out var res), Is.True,
                    $"Negative-X flipped Rigidbody2D Box with offset.x=+1 has world box at [-1.5,-0.5] and must not collide with wall at +1, got {res.Failure}");
            }

            // (d) 1.5x parent scale + Rigidbody2D child Box must match live GetShapes identically.
            {
                float yOff = 1700f;
                CreateBox("R203_WallParent", "Solid", new Vector2(3f, yOff), Vector2.one);
                var parentGo = new GameObject("R203_ParentScale");
                parentGo.transform.position = new Vector3(0f, yOff, 0f);
                parentGo.transform.localScale = new Vector3(1.5f, 1.5f, 1f);
                var rootGo = new GameObject("R203_RbUnderScaledParent");
                rootGo.layer = ActorLayer;
                rootGo.transform.SetParent(parentGo.transform, false);
                rootGo.transform.position = new Vector3(-3f, yOff, 0f);
                var rb = rootGo.AddComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.simulated = true;
                var box = rootGo.AddComponent<BoxCollider2D>();
                box.size = new Vector2(1f, 1f); // world width = 1.5 (half = 0.75)
                box.edgeRadius = 0f;
                createdObjects.Add(parentGo);
                Physics2D.SyncTransforms();

                // At x=1.5, box right edge is 2.25 vs wall left edge 2.5 (clearance 0.25 -> must pass; double-scaled 1.5^2 would give 2.625 and falsely fail!).
                var qPass = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(1.5f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, box, in qPass, out var resPass), Is.True,
                    $"1.5x parent-scaled Rigidbody2D Box at x=1.5 (0.25u clear of wall) must succeed, got {resPass.Failure}");
            }
        }

        [Test]
        public void AstraAuditR2_04_NonZeroBoundaryOffsetAtLargeCoords_DoublePrecisionEquivalence()
        {
            // Compare (transform=0, offset=0) vs equivalent (transform=-3/2048, offset=+3/2048) and opposite sign.
            float[] offsets = { 0f, 3f / 2048f, -3f / 2048f };
            for (int oi = 0; oi < offsets.Length; oi++)
            {
                float off = offsets[oi];
                float yOff = 1740f + oi * 20f;
                var boundary = CreatePolygon($"R204_Boundary_{oi}", "Air", new Vector2(-off, yOff), new[]
                {
                    new Vector2(65534.5f, -2f),
                    new Vector2(65540f, -2f),
                    new Vector2(65540f, 2f),
                    new Vector2(65534.5f, 2f)
                });
                boundary.offset = new Vector2(off, 0f);
                boundary.enabled = false;

                var rootGo = new GameObject($"R204_Root_{oi}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65537.875f, yOff, 0f);
                var childGo = new GameObject($"R204_Child_{oi}");
                childGo.layer = ActorLayer;
                childGo.transform.SetParent(rootGo.transform, false);
                childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                var body = childGo.AddComponent<BoxCollider2D>();
                body.size = Vector2.one;
                body.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var qZero = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65534.875f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    boundary: boundary);

                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in qZero, out var res), Is.False,
                    $"R2-04 offset={off:R}: zero-clearance boundary landing must fail in TryResolve.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.OutsideBoundary));
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in qZero, out _), Is.False);
            }
        }

        [Test]
        public void AstraAuditR2_05_ScaledParent7x_BitExactFixedPointCommitAndRepeatWriteIdempotence()
        {
            float[] maxDists = { 0.01f, 0.00001f };
            for (int mi = 0; mi < maxDists.Length; mi++)
            {
                float yOff = 1800f + mi * 20f;
                var parentGo = new GameObject($"R205_Parent7x_{mi}");
                parentGo.transform.position = new Vector3(0f, yOff, 0f);
                parentGo.transform.localScale = new Vector3(7f, 7f, 1f);
                var rootGo = new GameObject($"R205_Root7x_{mi}");
                rootGo.layer = ActorLayer;
                rootGo.transform.SetParent(parentGo.transform, false);
                rootGo.transform.localPosition = new Vector3(14f, 0f, 0f);
                var body = rootGo.AddComponent<CircleCollider2D>();
                body.radius = 0.25f;
                createdObjects.Add(parentGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(102.4f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: maxDists[mi],
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);

                bool resolved = TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var res);
                bool committed = TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var commitRes);
                Assert.That(committed, Is.EqualTo(resolved), $"R2-05 maxDist={maxDists[mi]}: TryResolve and TryResolveAndSet must agree.");
                if (committed)
                {
                    Assert.That(rootGo.transform.position.x, Is.EqualTo(commitRes.RootPosition.x),
                        $"R2-05 maxDist={maxDists[mi]}: committed root.position.x must equal RootPosition.x bit-exact.");
                    Assert.That(rootGo.transform.position.y, Is.EqualTo(commitRes.RootPosition.y),
                        $"R2-05 maxDist={maxDists[mi]}: committed root.position.y must equal RootPosition.y bit-exact.");
                    // Re-writing root.position = RootPosition a second time must be a true bitwise fixed point!
                    rootGo.transform.position = new Vector3(commitRes.RootPosition.x, commitRes.RootPosition.y, rootGo.transform.position.z);
                    Assert.That(rootGo.transform.position.x, Is.EqualTo(commitRes.RootPosition.x),
                        $"R2-05 maxDist={maxDists[mi]}: second write drifted away from resolved RootPosition.x!");
                    double actualDist = Vector2.Distance(commitRes.RootPosition, q.TargetPosition);
                    Assert.That(actualDist, Is.LessThanOrEqualTo(maxDists[mi] + 1e-7),
                        $"R2-05 maxDist={maxDists[mi]}: committed distance {actualDist:G9} exceeded strict maxDist budget.");
                }
            }
        }

        [Test]
        public void AstraAuditR2_06_FineToCoarseInwardRoundingTightRadius_AcceptedForTerrainAndNonTerrain()
        {
            string[] layers = { "Solid", "DynamicBlocker" };
            for (int li = 0; li < layers.Length; li++)
            {
                float yOff = 1860f + li * 20f;
                // Ideal gap = +0.00048828125 < 0.001, but actual float32 quantized gap = +0.00341796875 >= 0.001!
                CreateCircle($"R206_Obs_{li}", layers[li], new Vector2(65538f, yOff), 0.49658203125f);
                var rootGo = new GameObject($"R206_Root_{li}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65534.875f, yOff, 0f);
                var childGo = new GameObject($"R206_Child_{li}");
                childGo.layer = ActorLayer;
                childGo.transform.SetParent(rootGo.transform, false);
                childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                var body = childGo.AddComponent<BoxCollider2D>();
                body.size = new Vector2(1.005859375f, 1f);
                body.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65536.875f, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask | DynamicBlockerLayerMask,
                    solidTerrainMask: SolidLayerMask);

                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var res), Is.True,
                    $"R2-06 layer={layers[li]}: safe inward-rounded landing (live gap 0.00342 >= 0.001) must succeed at MaxDist=0, got {res.Failure}");
                Assert.That(res.RootPosition.x, Is.EqualTo(65536.875f));
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var commitRes), Is.True,
                    $"R2-06 layer={layers[li]}: TryResolveAndSet must also succeed, got {commitRes.Failure}");
            }
        }

        [Test]
        public void AstraAuditR2_07_LowerEndpointIntervalOverflow_IrrelevantBelowInvariantAndInBandFailsClosed()
        {
            // (a) Irrelevant segments strictly below L.Y: N=256 and N=257 both select primary side (3,0) identically.
            int[] belowCounts = { 256, 257 };
            for (int ci = 0; ci < belowCounts.Length; ci++)
            {
                int n = belowCounts[ci];
                Vector2 o = new Vector2(ci * 40f, 1920f);
                // Step support edge from (0.51, 1.5) to (1.5, 1.5) penetrated by direct sweep from (0,2) to (3,0).
                CreateEdge($"R207_Step_{n}", "Solid", o, 0f, new[] { new Vector2(0.51f, 1.5f), new Vector2(1.5f, 1.5f) });
                // Add N zig-zag segments strictly below L.Y=0 in chunks of 64 segments.
                for (int start = 0; start < n; start += 64)
                {
                    int segs = Math.Min(64, n - start);
                    var pts = new Vector2[segs + 1];
                    for (int k = 0; k <= segs; k++)
                    {
                        int idx = start + k;
                        pts[k] = new Vector2(3f + ((idx & 1) == 0 ? 0.125f : -0.125f), -0.75f - idx / 256f);
                    }
                    CreateEdge($"R207_Below_{n}_{start}", "Solid", o, 0f, pts);
                }

                var body = CreatePlayerBody(o + new Vector2(0f, 2f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 0f),
                    preferredOffset: new Vector2(3f, 0f),
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: true,
                    allowStepSupportTraversal: true,
                    allowThroughFullHeightWall: false);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"R2-07 below N={n}: irrelevant segments below L.Y must not fail or flip to mirrored side, got {res.Failure}");
                Assert.That(res.RootPosition.x, Is.EqualTo(o.x + 3f).Within(1e-4f));
            }

            // (b) 257 genuine segments INSIDE (L.Y, H.Y) at x=3 (y in [1.15, 1.45], clear of direct sweep top ~0.92 at x=2.875)
            // exceed BlockedScratch[256] -> must fail closed with BudgetExhausted even when mirrored side is open!
            {
                Vector2 o = new Vector2(100f, 1920f);
                CreateEdge("R207_InBandStep", "Solid", o, 0f, new[] { new Vector2(0.51f, 1.5f), new Vector2(1.5f, 1.5f) });
                int n = 257;
                for (int start = 0; start < n; start += 64)
                {
                    int segs = Math.Min(64, n - start);
                    var pts = new Vector2[segs + 1];
                    for (int k = 0; k <= segs; k++)
                    {
                        int idx = start + k;
                        pts[k] = new Vector2(3f + ((idx & 1) == 0 ? 0.125f : -0.125f), 1.15f + idx * (0.30f / 257f));
                    }
                    CreateEdge($"R207_InBand_{start}", "Solid", o, 0f, pts);
                }

                var body = CreatePlayerBody(o + new Vector2(0f, 2f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var qMirrored = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 0f),
                    preferredOffset: new Vector2(3f, 0f),
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: true,
                    allowStepSupportTraversal: true,
                    allowThroughFullHeightWall: false);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in qMirrored, out var res), Is.False,
                    "R2-07 in-band 257 intervals must fail closed and never fall through to mirrored side.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted));
                Assert.That(res.BudgetExhausted, Is.True);
            }
        }

        [Test]
        public void AstraAuditR2_08_UlpNeighborOuterContourOverflow_PreservesGeometryOverflowFailure()
        {
            // Compare base offset (1/256 -> hits GeometryOverflow on base candidate) vs sub-ULP offset (3/2048 -> base fails NoPlacement, ULP neighbor hits GeometryOverflow).
            float[] offsetsY = { 1f / 256f, 3f / 2048f };
            for (int oi = 0; oi < offsetsY.Length; oi++)
            {
                float yBase = 65535f;
                float xOff = oi * 80f;
                CreateCircle($"R208_TopObs_{oi}", "Solid", new Vector2(xOff + 3f, yBase + 1f), 0.498046875f);
                CreateCircle($"R208_BotObs_{oi}", "Solid", new Vector2(xOff + 4.25f, yBase - 1f), 0.5f);
                CreateBox($"R208_Slab_{oi}", "Solid", new Vector2(xOff + 2f, yBase - 1.625f), new Vector2(4f, 0.25f));
                for (int i = 0; i < 64; i++)
                    CreateBox($"R208_Tooth_{oi}_{i}", "Solid", new Vector2(xOff + 0.03125f + i * 0.0625f, yBase - 1.5f), new Vector2(0.03125f, 0.25f));

                var body = CreatePlayerBody(new Vector2(xOff, yBase), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(xOff + 4f, yBase),
                    preferredOffset: new Vector2(0f, offsetsY[oi]),
                    maximumDistance: 0.1f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);

                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False,
                    $"R2-08 offsetY={offsetsY[oi]:R}: must fail closed on outer contour GeometryOverflow.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.GeometryOverflow),
                    $"R2-08 offsetY={offsetsY[oi]:R}: expected GeometryOverflow (never downgraded to BudgetExhausted), got {res.Failure}");
                Assert.That(res.BudgetExhausted, Is.True);
            }
        }

        [Test]
        public void AstraAuditR3_01_NegativeGap1UlpSlit_RemainsBlockedAcrossAllDeltas()
        {
            float[] deltas = { 0f, 1f / 2097152f, 1f / 1048576f, 1f / 524288f }; // 0, 2^-21, 2^-20, 2^-19
            for (int di = 0; di < deltas.Length; di++)
            {
                float d = deltas[di];
                float yOff = 2020f + di * 20f;
                CreateBox($"R301_L_{di}", "Solid", new Vector2(11f + d, yOff), Vector2.one);
                CreateBox($"R301_R_{di}", "Solid", new Vector2(13f - d, yOff), Vector2.one);
                var body = CreatePlayerBody(new Vector2(12f, yOff + 3f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                AssertSymmetricResult(body, new Vector2(12f, yOff + 3f), new Vector2(12f, yOff - 3f),
                    SolidLayerMask, default, expected: false, $"R3-01 negative-gap slit delta={d:G9}");

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(12f, yOff - 3f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False,
                    $"R3-01 delta={d:G9}: negative-gap vertical slit must remain blocked.");
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.TraversalBlocked));
            }
        }

        [Test]
        public void AstraAuditR3_02_LiveStartShallowSlopeAndCircleContact_RecoversCleanly()
        {
            // (a) 45-degree Solid Edge shallow contact at y=8193 where vertical lift (0.0009765625) exceeds Euclidean normal depth.
            {
                CreateEdge("R302_Slope45", "Solid", Vector2.zero, 0f,
                    new[] { new Vector2(-2f, 8190f), new Vector2(2f, 8194f) });
                var body = CreatePlayerBody(new Vector2(0f, 8193f), new Vector2(1f, 1.001220703125f), 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(0f, 8196f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"R3-02 45-degree shallow floor contact must recover cleanly, got {res.Failure}");
            }

            // (b) Horizontal Solid circle contact at y=65535 where live float32 penetrates -0.000488 while analytic gap is +0.00122.
            {
                CreateCircle("R302_Circle65535", "Solid", new Vector2(40f, 65534f), 0.49658203125f);
                var body = CreatePlayerBody(new Vector2(40f, 65535f), new Vector2(1f, 1.00439453125f), 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(40f, 65538f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"R3-02 live-only shallow circle contact at 65535 must recover cleanly, got {res.Failure}");
            }
        }

        [Test]
        public void AstraAuditR3_03_RigidbodyPolygonAcross65536_PreservesLocalCentreOffsetForHeightCap()
        {
            // d=3/1024 must be rejected with HeightExceeded at HighestCentreY=65534; d=0 control must succeed.
            float[] offsets = { 3f / 1024f, 0f };
            for (int oi = 0; oi < offsets.Length; oi++)
            {
                float d = offsets[oi];
                float xOff = oi * 20f;
                var rootGo = new GameObject($"R303_RbPoly_{oi}");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(xOff, 65538f, 0f);
                var rb = rootGo.AddComponent<Rigidbody2D>();
                rb.bodyType = RigidbodyType2D.Kinematic;
                rb.simulated = true;
                var poly = rootGo.AddComponent<PolygonCollider2D>();
                poly.SetPath(0, new[]
                {
                    new Vector2(-0.5f, -0.5f + d),
                    new Vector2(0.5f, -0.5f + d),
                    new Vector2(0.5f, 0.5f + d),
                    new Vector2(-0.5f, 0.5f + d)
                });
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(xOff, 65534f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: 65534f,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);

                bool ok = TeleportLandingModel2D.TryResolve(rootGo.transform, poly, in q, out var res);
                if (d > 0f)
                {
                    Assert.That(ok, Is.False, "R3-03 d=3/1024 RB polygon centre 65534.0039 exceeds HighestCentreY=65534.");
                    Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.HeightExceeded));
                }
                else
                {
                    Assert.That(ok, Is.True, $"R3-03 d=0 control must succeed, got {res.Failure}");
                }
            }
        }

        [Test]
        public void AstraAuditR3_04_PositiveSmallMaxDistance_EnforcesStrictFinalDistanceBudget()
        {
            float yOff = 2120f;
            var parentGo = new GameObject("R304_Parent");
            parentGo.transform.position = new Vector3(-64f, yOff, 0f);
            var rootGo = new GameObject("R304_Root");
            rootGo.layer = ActorLayer;
            rootGo.transform.SetParent(parentGo.transform, false);
            rootGo.transform.position = new Vector3(1f, yOff, 0f);
            var body = rootGo.AddComponent<CircleCollider2D>();
            body.radius = 0.25f;
            createdObjects.Add(parentGo);
            Physics2D.SyncTransforms();

            float targetX = 3f / 1048576f; // nearest parent-local representable root is 0 (dist = 2.861e-6)
            float[] maxDists = { 0f, 1e-6f, 1e-5f };
            bool[] expected = { false, false, true };
            for (int i = 0; i < maxDists.Length; i++)
            {
                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(targetX, yOff),
                    preferredOffset: Vector2.zero,
                    maximumDistance: maxDists[i],
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(rootGo.transform, body, in q, out var res), Is.EqualTo(expected[i]),
                    $"R3-04 maxDist={maxDists[i]:G9}: expected {expected[i]}, got {!expected[i]} (failure={res.Failure}, root={res.RootPosition.x:G9}).");
            }
        }

        [Test]
        public void AstraAuditR3_05_ZeroDistSubUlpPreferredOffset_ConsistentHeightAndIntent()
        {
            // (a) Unrepresentable +3/2048 Y offset at y=65535 rounds to 65535 and must satisfy HighestCentreY=65535.
            {
                var body = CreatePlayerBody(new Vector2(80f, 65532f), Vector2.one, 0f);
                Physics2D.SyncTransforms();
                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(80f, 65535f),
                    preferredOffset: new Vector2(0f, 3f / 2048f),
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: 65535f,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(body.transform, body, in q, out var res), Is.True,
                    $"R3-05(a): quantized root y=65535 satisfies HighestCentreY=65535, got {res.Failure}");
            }

            // (b) R2-06 Solid inward-rounding scene with sub-ULP PreferredOffset.x=3/2048 (same quantized root 65536.875) must still succeed.
            {
                float yOff = 2160f;
                CreateCircle("R305_Obs", "Solid", new Vector2(65538f, yOff), 0.49658203125f);
                var rootGo = new GameObject("R305_Root");
                rootGo.layer = ActorLayer;
                rootGo.transform.position = new Vector3(65534.875f, yOff, 0f);
                var childGo = new GameObject("R305_Child");
                childGo.layer = ActorLayer;
                childGo.transform.SetParent(rootGo.transform, false);
                childGo.transform.localPosition = new Vector3(0.125f, 0f, 0f);
                var body = childGo.AddComponent<BoxCollider2D>();
                body.size = new Vector2(1.005859375f, 1f);
                body.edgeRadius = 0f;
                createdObjects.Add(rootGo);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: new Vector2(65536.875f, yOff),
                    preferredOffset: new Vector2(3f / 2048f, 0f),
                    maximumDistance: 0f,
                    clearance: 0.001f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask,
                    allowMirroredHorizontalSide: false);
                Assert.That(TeleportLandingModel2D.TryResolveAndSet(rootGo.transform, body, in q, out var res), Is.True,
                    $"R3-05(b): sub-ULP offset mapping to identical quantized root 65536.875 must succeed, got {res.Failure}");
            }
        }

        [Test]
        public void AstraAuditR3_06_StartSupportRecoveryBuriedSegments_InvariantAndTrueOverflowReportsBudgetExhausted()
        {
            // (a) 255 and 256 buried segments strictly below floor surface must both recover cleanly.
            int[] buriedCounts = { 255, 256 };
            for (int bi = 0; bi < buriedCounts.Length; bi++)
            {
                int n = buriedCounts[bi];
                Vector2 o = new Vector2(bi * 40f, 2220f);
                CreateBox($"R306_Ground_{n}", "Solid", o + new Vector2(0f, -1f), new Vector2(20f, 2f));
                for (int start = 0; start < n; start += 64)
                {
                    int segs = Math.Min(64, n - start);
                    var pts = new Vector2[segs + 1];
                    for (int k = 0; k <= segs; k++)
                    {
                        int idx = start + k;
                        pts[k] = new Vector2((idx & 1) == 0 ? 0.125f : -0.125f, -0.75f - idx / 512f);
                    }
                    CreateEdge($"R306_Buried_{n}_{start}", "Solid", o, 0f, pts);
                }

                var body = CreatePlayerBody(o + new Vector2(0f, 0.485f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 3f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.True,
                    $"R3-06 buried N={n}: underground segments must not break shallow floor recovery, got {res.Failure}");
            }

            // (b) 257 genuine intervals crossing refY at start X must report BudgetExhausted (not InvalidStartPenetration).
            {
                Vector2 o = new Vector2(100f, 2220f);
                CreateBox("R306_OvGround", "Solid", o + new Vector2(0f, -1f), new Vector2(20f, 2f));
                int n = 257;
                for (int start = 0; start < n; start += 64)
                {
                    int segs = Math.Min(64, n - start);
                    var pts = new Vector2[segs + 1];
                    for (int k = 0; k <= segs; k++)
                    {
                        int idx = start + k;
                        pts[k] = new Vector2((idx & 1) == 0 ? 0.125f : -0.125f, 0.002f + idx * (0.005f / 257f));
                    }
                    CreateEdge($"R306_OvEdge_{start}", "Solid", o, 0f, pts);
                }

                var body = CreatePlayerBody(o + new Vector2(0f, 0.485f), Vector2.one, 0f);
                Physics2D.SyncTransforms();

                var q = new TeleportLandingQuery2D(
                    targetPosition: o + new Vector2(0f, 3f),
                    preferredOffset: Vector2.zero,
                    maximumDistance: 0f,
                    clearance: 0.02f,
                    highestCentreY: float.PositiveInfinity,
                    blockingMask: SolidLayerMask,
                    solidTerrainMask: SolidLayerMask);
                Assert.That(TeleportLandingModel2D.TryResolve(body.transform, body, in q, out var res), Is.False);
                Assert.That(res.Failure, Is.EqualTo(TeleportLandingFailure2D.BudgetExhausted),
                    $"R3-06 genuine start support interval overflow must report BudgetExhausted, got {res.Failure}");
                Assert.That(res.BudgetExhausted, Is.True);
            }
        }

        private static int ResolveTestLayer(string layerName) => layerName switch
        {
            "Solid" => SolidLayer,
            "Air" => AirLayer,
            "DynamicBlocker" => DynamicBlockerLayer,
            "Actor" => ActorLayer,
            _ => throw new ArgumentOutOfRangeException(nameof(layerName), layerName, "Unknown test layer.")
        };

        private static TeleportLandingQuery2D MakeQuery(
            Vector2 target, Vector2 offset, float highestCentreY, LayerMask solid, LayerMask air) =>
            new(
                targetPosition: target,
                preferredOffset: offset,
                maximumDistance: 9.6f,
                clearance: 0.02f,
                highestCentreY: highestCentreY,
                blockingMask: solid,
                solidTerrainMask: solid,
                nonExemptTerrainMask: air,
                triggerBlockingMask: solid,
                ignoredLayers: default,
                ignoredTargetRoot: null,
                boundary: null);

        private BoxCollider2D CreatePlayerBody(Vector2 pos, Vector2 size, float edgeRadius)
        {
            var go = new GameObject("PlayerBody");
            go.layer = ResolveTestLayer("Actor");
            go.transform.position = pos;
            var box = go.AddComponent<BoxCollider2D>();
            box.size = size;
            box.edgeRadius = edgeRadius;
            createdObjects.Add(go);
            return box;
        }

        private BoxCollider2D CreateBox(string name, string layerName, Vector2 pos, Vector2 size)
        {
            var go = new GameObject(name);
            go.layer = ResolveTestLayer(layerName);
            go.transform.position = pos;
            var box = go.AddComponent<BoxCollider2D>();
            box.size = size;
            createdObjects.Add(go);
            return box;
        }

        private CompositeCollider2D BuildThreeStepCompositeTerrace(Vector2 origin, CompositeCollider2D.GeometryType geometry)
        {
            var tile = ScriptableObject.CreateInstance<Tile>();
            tile.colliderType = Tile.ColliderType.Grid;
            createdAssets.Add(tile);

            var grid = new GameObject("RoomFight6_005_Grid");
            grid.transform.position = origin;
            grid.AddComponent<Grid>();
            createdObjects.Add(grid);

            var child = new GameObject("Ground");
            child.SetActive(false);
            child.transform.SetParent(grid.transform, false);
            child.layer = ResolveTestLayer("Solid");
            var map = child.AddComponent<Tilemap>();
            var tileCol = child.AddComponent<TilemapCollider2D>();
            child.AddComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Static;
            var composite = child.AddComponent<CompositeCollider2D>();
            composite.geometryType = geometry;
            composite.generationType = CompositeCollider2D.GenerationType.Manual;
            tileCol.compositeOperation = Collider2D.CompositeOperation.Merge;
            child.SetActive(true);

            // Lower terrace: x in [0, 28), top y = -1 (rows -4..-2)
            for (int x = 0; x < 28; x++)
                for (int y = -4; y <= -2; y++)
                    map.SetTile(new Vector3Int(x, y, 0), tile);
            // Middle terrace: x in [28, 40), top y = +1 (rows -4..0)
            for (int x = 28; x < 40; x++)
                for (int y = -4; y <= 0; y++)
                    map.SetTile(new Vector3Int(x, y, 0), tile);
            // Upper terrace: x in [40, 60), top y = +3 (rows -4..+2)
            for (int x = 40; x < 60; x++)
                for (int y = -4; y <= 2; y++)
                    map.SetTile(new Vector3Int(x, y, 0), tile);

            tileCol.ProcessTilemapChanges();
            composite.GenerateGeometry();
            return composite;
        }
    }
}
