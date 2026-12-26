#if ZEROENGINE_PHYSICS2D
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Actor;
using ZeroEngine.Actor.Physics2D;

namespace ZeroEngine.Tests.Actor
{
    [TestFixture]
    public sealed class ActorContainment2DTests
    {
        private readonly List<Object> owned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = owned.Count - 1; i >= 0; i--)
                if (owned[i]) Object.DestroyImmediate(owned[i]);
            owned.Clear();
        }

        [Test]
        public void TryRaycastSupportingCollider_SkipsPerColliderAndLayerIgnoredForegrounds_WhileSolidOccluderBlocks()
        {
            var prevSimMode = UnityEngine.Physics2D.simulationMode;
            const int actorLayer = 28;
            const int ignoredLayer = 29;
            const int floorLayer = 30;
            bool prevLayerIgnore = UnityEngine.Physics2D.GetIgnoreLayerCollision(actorLayer, ignoredLayer);
            UnityEngine.Physics2D.simulationMode = SimulationMode2D.Script;
            try
            {
                LayerMask supportMask = (1 << ignoredLayer) | (1 << floorLayer);

                var actorGo = Track(new GameObject("RayActor") { layer = actorLayer });
                actorGo.transform.position = new Vector3(400f, 12f, 0f);
                var actorRb = actorGo.AddComponent<Rigidbody2D>();
                actorRb.bodyType = RigidbodyType2D.Dynamic;
                var actorCol = actorGo.AddComponent<BoxCollider2D>();
                actorCol.size = new Vector2(0.8f, 1.6f);

                // Foreground collider directly beneath actor's feet (y = 11.05..11.25)
                var fgGo = Track(new GameObject("IgnoredForeground") { layer = ignoredLayer });
                fgGo.transform.position = new Vector3(400f, 11.15f, 0f);
                var fgCol = fgGo.AddComponent<BoxCollider2D>();
                fgCol.size = new Vector2(4f, 0.2f);

                // Real floor beneath foreground (y = 10.6..11.0)
                var floorGo = Track(new GameObject("RealFloor") { layer = floorLayer });
                floorGo.transform.position = new Vector3(400f, 10.8f, 0f);
                var floorCol = floorGo.AddComponent<BoxCollider2D>();
                floorCol.size = new Vector2(6f, 0.4f);

                UnityEngine.Physics2D.SyncTransforms();

                // 1) Solid non-ignored foreground must occlude realFloor
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, ignoredLayer, false);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, fgCol, false);
                Assert.That(
                    ActorPlatformSupport2D.TryRaycastSupportingCollider(actorCol, floorCol, 0.6f, supportMask, out _),
                    Is.False,
                    "Non-ignored foreground must occlude real floor.");

                // 2) Per-collider IgnoreCollision foreground must be skipped to hit realFloor
                UnityEngine.Physics2D.IgnoreCollision(actorCol, fgCol, true);
                Assert.That(
                    ActorPlatformSupport2D.TryRaycastSupportingCollider(actorCol, floorCol, 0.6f, supportMask, out var hitByColliderIgnore),
                    Is.True,
                    "Per-collider ignored foreground must be skipped to hit realFloor.");
                Assert.That(hitByColliderIgnore.collider, Is.SameAs(floorCol));

                // 3) Layer-only IgnoreLayerCollision foreground must also be skipped (closes R3-M1)
                UnityEngine.Physics2D.IgnoreCollision(actorCol, fgCol, false);
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, ignoredLayer, true);
                Assert.That(
                    ActorPlatformSupport2D.TryRaycastSupportingCollider(actorCol, floorCol, 0.6f, supportMask, out var hitByLayerIgnore),
                    Is.True,
                    "Layer-ignored foreground must be skipped to hit realFloor.");
                Assert.That(hitByLayerIgnore.collider, Is.SameAs(floorCol));

                // 4) Restoring layer collision makes foreground occlude again
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, ignoredLayer, false);
                Assert.That(
                    ActorPlatformSupport2D.TryRaycastSupportingCollider(actorCol, floorCol, 0.6f, supportMask, out _),
                    Is.False,
                    "Restored foreground must occlude realFloor again.");

                // 5) TryGetPhysicsBodyBounds compensates for both interpolated Transform lag and direct RB.position moves
                actorGo.transform.position = new Vector3(400f, 12f, 0f);
                actorRb.position = new Vector2(400f, 12f);
                UnityEngine.Physics2D.SyncTransforms();
                actorGo.transform.position = new Vector3(403.5f, 14.5f, 0f);
                Assert.That(ActorPlatformSupport2D.TryGetPhysicsBodyBounds(actorCol, out Bounds physBounds), Is.True);
                Assert.That(physBounds.center.x, Is.EqualTo(400f).Within(1e-3f));
                Assert.That(physBounds.center.y, Is.EqualTo(12f).Within(1e-3f));

                actorRb.position = new Vector2(406f, 13f);
                Assert.That(ActorPlatformSupport2D.TryGetPhysicsBodyBounds(actorCol, out Bounds movedRbBounds), Is.True);
                Assert.That(movedRbBounds.center.x, Is.EqualTo(406f).Within(1e-3f));
                Assert.That(movedRbBounds.center.y, Is.EqualTo(13f).Within(1e-3f));
            }
            finally
            {
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, ignoredLayer, prevLayerIgnore);
                UnityEngine.Physics2D.simulationMode = prevSimMode;
            }
        }

        [Test]
        public void SpatialSensor2D_SkipsPerColliderAndLayerIgnoredWallsCeilingAndLedge_AndHandlesOverflow()
        {
            var prevSimMode = UnityEngine.Physics2D.simulationMode;
            const int actorLayer = 28;
            const int wallLayer = 29;
            const int solidBackLayer = 30;
            bool prevLayerIgnore = UnityEngine.Physics2D.GetIgnoreLayerCollision(actorLayer, wallLayer);
            UnityEngine.Physics2D.simulationMode = SimulationMode2D.Script;
            try
            {
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, wallLayer, false);
                LayerMask mask = (1 << wallLayer) | (1 << solidBackLayer);

                var actorGo = Track(new GameObject("SensorActor") { layer = actorLayer });
                actorGo.transform.position = new Vector3(500f, 20f, 0f);
                var actorCol = actorGo.AddComponent<BoxCollider2D>();
                actorCol.size = new Vector2(1f, 2f);
                var sensor = actorGo.AddComponent<SpatialSensor2D>();
                SetPrivateField(sensor, "bodyCollider", actorCol);
                SetPrivateField(sensor, "groundMask", mask);
                SetPrivateField(sensor, "wallMask", mask);
                SetPrivateField(sensor, "groundCheckDistance", 0.3f);
                SetPrivateField(sensor, "wallCheckDistance", 0.5f);
                SetPrivateField(sensor, "ledgeCheckDistance", 0.6f);

                // Floor directly under actor only (not ahead; aheadFoot is at x = 500.512)
                var floorGo = Track(new GameObject("SensorFloor") { layer = solidBackLayer });
                floorGo.transform.position = new Vector3(500f, 18.8f, 0f);
                var floorCol = floorGo.AddComponent<BoxCollider2D>();
                floorCol.size = new Vector2(0.9f, 0.3f);

                // Ignored front wall, back wall, ceiling, and fake ledge-ahead platform (covers x = 500.512)
                var frontGo = Track(new GameObject("IgnoredFrontWall") { layer = wallLayer });
                frontGo.transform.position = new Vector3(500.75f, 20f, 0f);
                var frontCol = frontGo.AddComponent<BoxCollider2D>();
                frontCol.size = new Vector2(0.2f, 2f);

                var backGo = Track(new GameObject("IgnoredBackWall") { layer = wallLayer });
                backGo.transform.position = new Vector3(499.25f, 20f, 0f);
                var backCol = backGo.AddComponent<BoxCollider2D>();
                backCol.size = new Vector2(0.2f, 2f);

                var ceilGo = Track(new GameObject("IgnoredCeiling") { layer = wallLayer });
                ceilGo.transform.position = new Vector3(500f, 21.15f, 0f);
                var ceilCol = ceilGo.AddComponent<BoxCollider2D>();
                ceilCol.size = new Vector2(2f, 0.2f);

                var fakeAheadGo = Track(new GameObject("IgnoredAheadFloor") { layer = wallLayer });
                fakeAheadGo.transform.position = new Vector3(500.75f, 18.8f, 0f);
                var fakeAheadCol = fakeAheadGo.AddComponent<BoxCollider2D>();
                fakeAheadCol.size = new Vector2(0.55f, 0.3f);

                UnityEngine.Physics2D.SyncTransforms();

                var solidSense = sensor.Sample(1);
                Assert.That(solidSense.IsGrounded, Is.True);
                Assert.That(solidSense.IsTouchingFrontWall, Is.True);
                Assert.That(solidSense.IsTouchingBackWall, Is.True);
                Assert.That(solidSense.IsTouchingCeiling, Is.True);
                Assert.That(solidSense.HasLedgeAhead, Is.False);

                // Per-collider IgnoreCollision clears all 4 phantom hits
                UnityEngine.Physics2D.IgnoreCollision(actorCol, frontCol, true);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, backCol, true);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, ceilCol, true);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, fakeAheadCol, true);
                var ignoredByCol = sensor.Sample(1);
                Assert.That(ignoredByCol.IsGrounded, Is.True);
                Assert.That(ignoredByCol.IsTouchingFrontWall, Is.False);
                Assert.That(ignoredByCol.IsTouchingBackWall, Is.False);
                Assert.That(ignoredByCol.IsTouchingCeiling, Is.False);
                Assert.That(ignoredByCol.HasLedgeAhead, Is.True);

                // Layer-level IgnoreLayerCollision clears all 4 phantom hits even without per-collider IgnoreCollision
                UnityEngine.Physics2D.IgnoreCollision(actorCol, frontCol, false);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, backCol, false);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, ceilCol, false);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, fakeAheadCol, false);
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, wallLayer, true);
                var ignoredByLayer = sensor.Sample(1);
                Assert.That(ignoredByLayer.IsTouchingFrontWall, Is.False);
                Assert.That(ignoredByLayer.IsTouchingBackWall, Is.False);
                Assert.That(ignoredByLayer.IsTouchingCeiling, Is.False);
                Assert.That(ignoredByLayer.HasLedgeAhead, Is.True);

                // Overflow test: 18 ignored colliders in front of a 19th solid wall still finds the solid wall
                for (int i = 0; i < 18; i++)
                {
                    var stackGo = Track(new GameObject($"IgnoredStack_{i}") { layer = wallLayer });
                    stackGo.transform.position = new Vector3(500.6f + i * 0.01f, 20f, 0f);
                    var stackCol = stackGo.AddComponent<BoxCollider2D>();
                    stackCol.size = new Vector2(0.05f, 1.5f);
                }

                var realFarWallGo = Track(new GameObject("RealFarWall") { layer = solidBackLayer });
                realFarWallGo.transform.position = new Vector3(500.9f, 20f, 0f);
                var realFarWallCol = realFarWallGo.AddComponent<BoxCollider2D>();
                realFarWallCol.size = new Vector2(0.1f, 2f);
                UnityEngine.Physics2D.SyncTransforms();

                RaycastHit2D overflowHit = SpatialSensor2D.RaycastRespectingIgnored(
                    actorCol, new Vector2(500.5f, 20f), Vector2.right, 1.0f, mask);
                Assert.That(overflowHit.collider, Is.SameAs(realFarWallCol),
                    "Overflow scratch must find solid wall past >16 ignored foreground hits.");
            }
            finally
            {
                UnityEngine.Physics2D.IgnoreLayerCollision(actorLayer, wallLayer, prevLayerIgnore);
                UnityEngine.Physics2D.simulationMode = prevSimMode;
            }
        }

        [Test]
        public void ActorPlatformCarryTracker2D_ClearCarryForCollider_SeparatesLiveGraceExternalHostAndStationarySwitch()
        {
            var prevSimMode = UnityEngine.Physics2D.simulationMode;
            const int platLayer = 30;
            LayerMask platMask = 1 << platLayer;
            UnityEngine.Physics2D.simulationMode = SimulationMode2D.Script;
            try
            {
                var platLGo = Track(new GameObject("MovingPlatL") { layer = platLayer });
                platLGo.transform.position = new Vector3(600f, 10f, 0f);
                var platLRb = platLGo.AddComponent<Rigidbody2D>();
                platLRb.bodyType = RigidbodyType2D.Kinematic;
                var platLCol = platLGo.AddComponent<BoxCollider2D>();
                platLCol.size = new Vector2(5f, 1f);
                var driverL = KinematicPlatformVelocity2D.Ensure(platLRb);

                var platRGo = Track(new GameObject("StationaryPlatR") { layer = platLayer });
                platRGo.transform.position = new Vector3(620f, 10f, 0f);
                var platRRb = platRGo.AddComponent<Rigidbody2D>();
                platRRb.bodyType = RigidbodyType2D.Kinematic;
                var platRCol = platRGo.AddComponent<BoxCollider2D>();
                platRCol.size = new Vector2(5f, 1f);

                var riderGo = Track(new GameObject("CarryRider"));
                var riderRb = riderGo.AddComponent<Rigidbody2D>();
                riderRb.bodyType = RigidbodyType2D.Dynamic;
                riderRb.gravityScale = 1f;
                var riderCol = riderGo.AddComponent<BoxCollider2D>();
                riderCol.size = new Vector2(0.8f, 1.4f);
                var motor = riderGo.AddComponent<ActorMotor2D>();
                motor.BindComponents();

                // 1) Live carry on L: clearing R does nothing; clearing L strips carry & body velocity
                Vector2 posOnL = new(600f, 10.5f + 0.7f);
                riderGo.transform.position = posOnL;
                riderRb.position = posOnL;
                riderRb.linearVelocity = Vector2.zero;
                UnityEngine.Physics2D.SyncTransforms();
                for (int i = 0; i < 4; i++) UnityEngine.Physics2D.Simulate(0.02f);

                driverL.SetDrivenVelocity(new Vector2(8f, 0f));
                motor.SyncFromBody(riderCol, platMask);
                Assert.That(motor.HasPlatformCarry, Is.True);
                Assert.That(motor.PlatformCarryTracker.CarriedCollider, Is.SameAs(platLCol));
                Assert.That(riderRb.linearVelocity.x, Is.EqualTo(8f).Within(1e-3f));

                Assert.That(motor.ClearPlatformCarryForCollider(platRCol), Is.False);
                Assert.That(motor.HasPlatformCarry, Is.True);

                Assert.That(motor.ClearPlatformCarryForCollider(platLCol), Is.True);
                Assert.That(motor.HasPlatformCarry, Is.False);
                Assert.That(motor.PlatformCarryTracker.CarriedCollider, Is.Null);
                Assert.That(riderRb.linearVelocity.x, Is.EqualTo(0f).Within(1e-3f));

                // 2) Live carry on L -> externally simulated host (stripBodyVelocity: false): resets tracker without mutating authoritative RB velocity
                driverL.SetDrivenVelocity(new Vector2(7f, 0f));
                motor.SyncFromBody(riderCol, platMask);
                Assert.That(motor.HasPlatformCarry, Is.True);
                riderRb.linearVelocity = new Vector2(12f, -1f);
                Assert.That(motor.ClearPlatformCarryForCollider(platLCol, enablePlatformCarry: false, stripBodyVelocity: false), Is.True);
                Assert.That(motor.PlatformCarryTracker.CarriedCollider, Is.Null);
                Assert.That(riderRb.linearVelocity.x, Is.EqualTo(12f).Within(1e-3f),
                    "Externally simulated clear must not overwrite authoritative rigidbody velocity.");
                Assert.That(motor.ClearPlatformCarryForCollider(platLCol, enablePlatformCarry: false, stripBodyVelocity: false), Is.False,
                    "Second clear after reset must be a no-op.");

                // 3) Moving L -> same-step stationary R switch (Astra R2 I1 invariant):
                //    Step-start grace belongs to L while carriedCollider is stationary R (no live carry).
                riderRb.linearVelocity = Vector2.zero;
                driverL.SetDrivenVelocity(new Vector2(6f, 0f));
                motor.SyncFromBody(riderCol, platMask);
                Assert.That(motor.HasPlatformCarry, Is.True);

                // Move rider onto stationary R in same FixedUpdate frame before syncing again
                Vector2 posOnR = new(620f, 10.5f + 0.7f);
                riderGo.transform.position = posOnR;
                riderRb.position = posOnR;
                riderRb.linearVelocity = Vector2.zero;
                UnityEngine.Physics2D.SyncTransforms();
                for (int i = 0; i < 3; i++) UnityEngine.Physics2D.Simulate(0.02f);

                // BeginPhysicsStep captures grace for L, then SyncCarry switches carriedCollider to stationary R (carry = 0)
                motor.SyncFromBody(riderCol, platMask);
                Assert.That(motor.HasPlatformCarry, Is.False);
                Assert.That(motor.PlatformCarryTracker.CarriedCollider, Is.SameAs(platRCol));
                Assert.That(motor.PlatformCarryTracker.StepStartCarriedCollider, Is.SameAs(platLCol));
                Assert.That(motor.HasPlatformCarryForCurrentStep, Is.True);

                // Clearing stationary R must NOT clear L's grace
                Assert.That(motor.ClearPlatformCarryForCollider(platRCol), Is.False,
                    "Stationary R has neither live carry nor step-start grace.");
                Assert.That(motor.HasPlatformCarryForCurrentStep, Is.True);

                // Clearing L clears ONLY grace while preserving carriedCollider == R
                Assert.That(motor.ClearPlatformCarryForCollider(platLCol), Is.True);
                Assert.That(motor.HasPlatformCarryForCurrentStep, Is.False);
                Assert.That(motor.PlatformCarryTracker.CarriedCollider, Is.SameAs(platRCol));
            }
            finally
            {
                UnityEngine.Physics2D.simulationMode = prevSimMode;
            }
        }

        [Test]
        public void ActorContainment2D_BoundsVelocityStrictFloorToleranceAndFullSpanPureSearch()
        {
            Rect arena = new(31f, 15f, 37f, 15f); // x in [31, 68], y in [15, 30]

            // 1) TransformRectToWorld / TransformPointToWorld with negative X scale
            var spaceGo = Track(new GameObject("FlippedSpace"));
            spaceGo.transform.position = new Vector3(100f, 50f, 0f);
            spaceGo.transform.localScale = new Vector3(-2f, 1f, 1f);
            Rect worldRect = ActorContainment2D.TransformRectToWorld(spaceGo.transform, new Rect(10f, 5f, 20f, 10f));
            Assert.That(worldRect.xMin, Is.EqualTo(40f).Within(1e-3f));
            Assert.That(worldRect.xMax, Is.EqualTo(80f).Within(1e-3f));
            Assert.That(worldRect.yMin, Is.EqualTo(55f).Within(1e-3f));
            Assert.That(worldRect.yMax, Is.EqualTo(65f).Within(1e-3f));

            // 2) Opposite-edge simultaneous breach (Left|Right and Floor|Ceiling) strips both outward signs
            Bounds oversized = new(new Vector3(49.5f, 22.5f, 0f), new Vector3(40f, 20f, 0f));
            Assert.That(
                ActorContainment2D.IsOutsideBounds(in oversized, in arena, 0.05f, 0.35f, 1.5f, out _, out var bothEdges),
                Is.True);
            Assert.That(bothEdges, Is.EqualTo(
                ContainmentBreachEdges2D.Left | ContainmentBreachEdges2D.Right |
                ContainmentBreachEdges2D.Floor | ContainmentBreachEdges2D.Ceiling));
            Assert.That(ActorContainment2D.StripOutwardVelocity(new Vector2(8f, 6f), bothEdges), Is.EqualTo(Vector2.zero));
            Assert.That(ActorContainment2D.StripOutwardVelocity(new Vector2(-8f, -6f), bothEdges), Is.EqualTo(Vector2.zero));

            // 3) Strict floorTolerance regression (closes R3-M2: 0f, 0.01f, and default 0.35f)
            Bounds bodyAt1497 = new(new Vector3(49f, 16.12f, 0f), new Vector3(0.7f, 2.3f, 0f)); // min.y = 14.97
            Assert.That(ActorContainment2D.IsBoundsSafelyInside(in bodyAt1497, in arena, 0.05f, floorTolerance: 0.35f), Is.True);
            Assert.That(ActorContainment2D.IsBoundsSafelyInside(in bodyAt1497, in arena, 0.05f, floorTolerance: 0.01f), Is.False,
                "Strict floorTolerance=0.01 must not treat min.y=14.97 as safely inside.");
            Assert.That(ActorContainment2D.IsBoundsSafelyInside(in bodyAt1497, in arena, 0.05f, floorTolerance: 0f), Is.False);
            Assert.That(
                ActorContainment2D.IsOutsideBounds(in bodyAt1497, in arena, 0.05f, floorTolerance: 0.01f, 1.5f, out _, out var floorEdge),
                Is.True);
            Assert.That(floorEdge, Is.EqualTo(ContainmentBreachEdges2D.Floor));

            // Pure solver must reject lastSafeRoot at min.y=14.97 when floorTolerance=0.01 and place min.y >= 14.99
            Vector2 strictOffset = new(0f, 1.15f);
            Vector2 strictSize = new(0.7f, 2.3f);
            Assert.That(
                ActorContainment2D.TryResolveSafeRootPositionPure(
                    strictOffset, strictSize, arena,
                    hasLastSafeRoot: true, lastSafeRoot: new Vector2(49f, 14.97f),
                    worldFallbackGroundPoint: new Vector2(49f, 14.97f),
                    searchStepX: 2f, floorTolerance: 0.01f,
                    isCenterSizeBlocked: null, out Vector2 strictResolved),
                Is.True);
            float strictResolvedMinY = (strictResolved + strictOffset).y - strictSize.y * 0.5f;
            Assert.That(strictResolvedMinY, Is.GreaterThanOrEqualTo(arena.yMin - 0.01f - 1e-4f));

            // Strict floorTolerance=0f resolves at or above yMin
            Assert.That(
                ActorContainment2D.TryResolveSafeRootPositionPure(
                    strictOffset, strictSize, arena,
                    hasLastSafeRoot: true, lastSafeRoot: new Vector2(49f, 14.995f),
                    worldFallbackGroundPoint: new Vector2(49f, 14.99f),
                    searchStepX: 2f, floorTolerance: 0f,
                    isCenterSizeBlocked: null, out Vector2 zeroTolResolved),
                Is.True);
            float zeroTolMinY = (zeroTolResolved + strictOffset).y - strictSize.y * 0.5f;
            Assert.That(zeroTolMinY, Is.GreaterThanOrEqualTo(arena.yMin - 1e-4f));

            // 4) Rejects oversized width or oversized height
            Assert.That(
                ActorContainment2D.TryResolveSafeRootPositionPure(
                    Vector2.zero, new Vector2(40f, 2f), arena, false, default, new Vector2(49f, 15.05f),
                    2f, 0.35f, null, out _),
                Is.False);
            Assert.That(
                ActorContainment2D.TryResolveSafeRootPositionPure(
                    Vector2.zero, new Vector2(1f, 15.02f), arena, false, default, new Vector2(49f, 15.05f),
                    2f, 0.35f, null, out _),
                Is.False);

            // 5) Wide arena full-span stride widening finds open slot beyond 64 * searchStepX within bounded queries
            Rect wideArena = new(162f, 15f, 74f, 15f); // x in [162, 236]
            int queries = 0;
            bool IsBlockedWide(Vector2 center, Vector2 _)
            {
                queries++;
                return center.x < 220f || center.x > 224f;
            }

            Assert.That(
                ActorContainment2D.TryResolveSafeRootPositionPure(
                    strictOffset, strictSize, wideArena,
                    hasLastSafeRoot: false, default,
                    worldFallbackGroundPoint: new Vector2(198f, 15.05f),
                    searchStepX: 0.25f, floorTolerance: 0.35f,
                    isCenterSizeBlocked: IsBlockedWide, out Vector2 wideResolved),
                Is.True);
            float wideCenterX = wideResolved.x + strictOffset.x;
            Assert.That(wideCenterX, Is.InRange(220f, 224f));
            Assert.That(queries, Is.LessThanOrEqualTo(150));

            // 6) Fully blocked fails closed
            Assert.That(
                ActorContainment2D.TryResolveSafeRootPositionPure(
                    strictOffset, strictSize, arena,
                    hasLastSafeRoot: true, new Vector2(49f, 15.05f),
                    worldFallbackGroundPoint: new Vector2(49f, 15.05f),
                    searchStepX: 2f, floorTolerance: 0.35f,
                    isCenterSizeBlocked: (_, _) => true, out _),
                Is.False);
        }

        [Test]
        public void ActorContainment2D_Physics_SkipsIgnoredAndDynamicBodies_AndFailsClosedOnStaticOverflow()
        {
            var prevSimMode = UnityEngine.Physics2D.simulationMode;
            const int actorLayer = 28;
            const int obstacleLayer = 30;
            UnityEngine.Physics2D.simulationMode = SimulationMode2D.Script;
            try
            {
                LayerMask obstacleMask = 1 << obstacleLayer;
                Rect arena = new(700f, 10f, 10f, 8f);
                Vector2 fallbackFeet = new(705f, 10.05f);
                Vector2 bodySize = new(0.8f, 1.6f);

                var actorGo = Track(new GameObject("ContainmentActor") { layer = actorLayer });
                actorGo.transform.position = new Vector3(690f, 12f, 0f);
                var actorCol = actorGo.AddComponent<BoxCollider2D>();
                actorCol.size = bodySize;

                // Dynamic body sitting at fallback spot must NOT block placement (even with length-1 scratch)
                var dynGo = Track(new GameObject("DynamicMob") { layer = obstacleLayer });
                dynGo.transform.position = new Vector3(705f, 10.85f, 0f);
                var dynRb = dynGo.AddComponent<Rigidbody2D>();
                dynRb.bodyType = RigidbodyType2D.Dynamic;
                var dynCol = dynGo.AddComponent<BoxCollider2D>();
                dynCol.size = new Vector2(1f, 1.5f);

                // Ignored static collider at fallback spot must also NOT block placement
                var ignGo = Track(new GameObject("IgnoredStatic") { layer = obstacleLayer });
                ignGo.transform.position = new Vector3(705f, 10.85f, 0f);
                var ignCol = ignGo.AddComponent<BoxCollider2D>();
                ignCol.size = new Vector2(1.5f, 1.5f);
                UnityEngine.Physics2D.IgnoreCollision(actorCol, ignCol, true);

                UnityEngine.Physics2D.SyncTransforms();

                var tinyScratch = new Collider2D[1];
                Assert.That(
                    ActorContainment2D.TryResolveSafeRootPositionPhysics(
                        actorCol, Vector2.zero, bodySize, arena, obstacleMask,
                        hasLastSafeRoot: false, default, fallbackFeet,
                        searchStepX: 2f, floorTolerance: 0.35f,
                        overlapScratch: tinyScratch, out Vector2 resolvedWithDynamicOnly),
                    Is.True,
                    "Dynamic + ignored colliders must not block placement even when caller passes a length-1 scratch.");
                Assert.That(resolvedWithDynamicOnly.x, Is.EqualTo(705f).Within(0.05f));

                // Adding a solid static cover over the entire arena must fail closed (never place into obstacle)
                var coverGo = Track(new GameObject("FullStaticCover") { layer = obstacleLayer });
                coverGo.transform.position = new Vector3(705f, 14f, 0f);
                var coverCol = coverGo.AddComponent<BoxCollider2D>();
                coverCol.size = new Vector2(12f, 10f);
                UnityEngine.Physics2D.SyncTransforms();

                Assert.That(
                    ActorContainment2D.TryResolveSafeRootPositionPhysics(
                        actorCol, Vector2.zero, bodySize, arena, obstacleMask,
                        hasLastSafeRoot: false, default, fallbackFeet,
                        searchStepX: 2f, floorTolerance: 0.35f,
                        overlapScratch: tinyScratch, out _),
                    Is.False,
                    "Static obstacle covering the arena must fail closed.");
            }
            finally
            {
                UnityEngine.Physics2D.simulationMode = prevSimMode;
            }
        }

        private static void SetPrivateField(object target, string fieldName, object value)
        {
            var field = target.GetType().GetField(
                fieldName,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, $"Expected field {fieldName} on {target.GetType().Name}.");
            field.SetValue(target, value);
        }

        private T Track<T>(T obj) where T : Object
        {
            owned.Add(obj);
            return obj;
        }
    }
}
#endif
