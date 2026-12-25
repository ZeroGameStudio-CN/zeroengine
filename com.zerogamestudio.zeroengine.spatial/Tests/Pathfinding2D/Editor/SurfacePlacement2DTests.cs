using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Pathfinding2D.Tests.Editor
{
    [TestFixture]
    public sealed class SurfacePlacement2DTests
    {
        private const int SolidLayer = 0;
        private const int OneWayLayer = 1;
        private static readonly LayerMask Solids = 1 << SolidLayer;
        private static readonly LayerMask AllGround = (1 << SolidLayer) | (1 << OneWayLayer);
        private static readonly Vector3 BaseOrigin = new(4000f, 4000f, 0f);

        private readonly List<GameObject> created = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = created.Count - 1; i >= 0; i--)
            {
                if (created[i]) Object.DestroyImmediate(created[i]);
            }
            created.Clear();
            Physics2D.SyncTransforms();
        }

        [TestCase(13f)]
        [TestCase(-1f)]
        public void TryResolveSurface_SeeksGroundAboveOrBelowMarkerAndPreservesZ(float yOffset)
        {
            var room = CreateRoot("RoomFlat");
            AddPlatform(room.transform, new Vector2(0f, -0.5f), new Vector2(20f, 1f));
            Physics2D.SyncTransforms();

            var bounds = new Bounds(BaseOrigin, new Vector3(30f, 40f, 0f));
            var marker = BaseOrigin + new Vector3(0f, yOffset, 2.5f);
            var options = new SurfacePlacementOptions2D(AllGround, AllGround, scopeRoot: room.transform, searchBounds: bounds);

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, marker, SurfaceBodyFootprint2D.FromBox(new Vector2(1f, 2f)),
                options, out var small, out var smallReport), Is.True);
            Assert.That(smallReport.FailureReason, Is.EqualTo(SurfacePlacementFailureReason.None));
            Assert.That(small.x, Is.EqualTo(marker.x).Within(0.003f));
            Assert.That(small.z, Is.EqualTo(marker.z));
            Assert.That(small.y - BaseOrigin.y - 1f, Is.InRange(0f, 0.035f));

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, marker, SurfaceBodyFootprint2D.FromBox(new Vector2(2f, 4f), new Vector2(0.1f, 0.25f)),
                options, out var large), Is.True);
            Assert.That(large.x, Is.EqualTo(marker.x).Within(0.003f));
            Assert.That(large.y - BaseOrigin.y - 1.75f, Is.InRange(0f, 0.035f));
        }

        [Test]
        public void TryResolveSurface_IsolatesScopeRootAndMovesOffPit()
        {
            var room = CreateRoot("ActiveRoom");
            var otherRoom = CreateRoot("OtherRoom");
            AddPlatform(otherRoom.transform, new Vector2(0f, -0.5f), new Vector2(2f, 1f));
            var floor = AddPlatform(room.transform, new Vector2(3.5f, -0.5f), new Vector2(4f, 1f));
            Physics2D.SyncTransforms();

            var bounds = new Bounds(BaseOrigin, new Vector3(18f, 30f, 0f));
            var marker = BaseOrigin + Vector3.up * 6f;
            var options = new SurfacePlacementOptions2D(AllGround, AllGround, scopeRoot: room.transform, searchBounds: bounds);

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, marker, SurfaceBodyFootprint2D.FromBox(new Vector2(1f, 2f)),
                options, out var placed), Is.True);
            Assert.That(placed.x - BaseOrigin.x, Is.InRange(1.5f, 4f));
            Assert.That(placed.y - BaseOrigin.y, Is.InRange(1f, 1.035f));

            floor.SetActive(false);
            Physics2D.SyncTransforms();

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, marker, SurfaceBodyFootprint2D.FromBox(new Vector2(1f, 2f)),
                options, out _, out var report), Is.False);
            Assert.That(report.FailureReason, Is.EqualTo(SurfacePlacementFailureReason.NoFloorFound));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TryResolveSurface_CompositeMultiStory_KeepsMarkedLayerAndRejectsBlockedStory(bool composite)
        {
            var room = CreateRoot("Stacked");
            var lower = AddPlatform(room.transform, new Vector2(0f, -0.5f), new Vector2(20f, 1f));
            var upper = AddPlatform(room.transform, new Vector2(0f, 2.85f), new Vector2(4f, 0.3f));
            if (composite) CombinePlatforms(room, lower, upper);
            Physics2D.SyncTransforms();

            var bounds = new Bounds(BaseOrigin, new Vector3(24f, 24f, 0f));
            var options = new SurfacePlacementOptions2D(AllGround, AllGround, scopeRoot: room.transform, searchBounds: bounds);
            var marker = BaseOrigin + Vector3.up * 1.1f;

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, marker, SurfaceBodyFootprint2D.FromBox(new Vector2(2f, 4f)),
                options, out var large), Is.True);
            Assert.That(large.y - BaseOrigin.y, Is.InRange(2f, 2.035f));
            Assert.That(Mathf.Abs(large.x - BaseOrigin.x), Is.GreaterThanOrEqualTo(3f));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TryResolveSurface_EmbeddedMarkerDistinguishesDeckTopFromCeilingUnderside(bool composite)
        {
            var room = CreateRoot("Embedded");
            var lower = AddPlatform(room.transform, new Vector2(0f, -0.5f), new Vector2(20f, 1f));
            var upper = AddPlatform(room.transform, new Vector2(0f, 4.8f), new Vector2(8f, 0.4f));
            if (composite) CombinePlatforms(room, lower, upper);
            Physics2D.SyncTransforms();

            var bounds = new Bounds(BaseOrigin, new Vector3(24f, 24f, 0f));
            var options = new SurfacePlacementOptions2D(AllGround, AllGround, scopeRoot: room.transform, searchBounds: bounds);

            // Near the top of upper slab (y = 4.9 inside [4.6, 5.0]) -> seats on upper slab (top = 5.0).
            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, BaseOrigin + Vector3.up * 4.9f,
                SurfaceBodyFootprint2D.FromBox(new Vector2(1f, 2f)), options, out var onUpper), Is.True);
            Assert.That(onUpper.y - BaseOrigin.y, Is.InRange(6f, 6.035f));

            // Near the underside of upper slab (y = 4.65 inside [4.6, 5.0]) -> stays on lower floor (top = 0.0).
            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, BaseOrigin + Vector3.up * 4.65f,
                SurfaceBodyFootprint2D.FromBox(new Vector2(1f, 2f)), options, out var onLower), Is.True);
            Assert.That(onLower.y - BaseOrigin.y, Is.InRange(1f, 1.035f));
        }

        [Test]
        public void TryResolveSurface_SlopedPlatform_SeatsBoxCleanlyWithoutClipping()
        {
            var room = CreateRoot("SlopeRoom");
            var slope = new GameObject("Slope");
            slope.layer = SolidLayer;
            slope.transform.SetParent(room.transform, false);
            var poly = slope.AddComponent<PolygonCollider2D>();
            poly.SetPath(0, new[]
            {
                new Vector2(-6f, -1f),
                new Vector2(6f, -1f),
                new Vector2(6f, 3f),
                new Vector2(-6f, 0f),
            });
            Physics2D.SyncTransforms();

            var bounds = new Bounds(BaseOrigin, new Vector3(20f, 20f, 0f));
            var options = new SurfacePlacementOptions2D(Solids, Solids, scopeRoot: room.transform, searchBounds: bounds);

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, BaseOrigin + new Vector3(0f, 4f, 0f),
                SurfaceBodyFootprint2D.FromBox(new Vector2(1.2f, 2f)), options, out var placed), Is.True);
            // At x = 0 on slope from (-6,0) to (6,3), surface y = 1.5; rise across half-width 0.6 is 0.15 -> center >= 2.65.
            Assert.That(placed.y - BaseOrigin.y, Is.GreaterThanOrEqualTo(2.65f));
        }

        [Test]
        public void TryResolveOffset_ThinOneTileFloor_NeverDropsBelowFloorAndAvoidsThinBarrierWall()
        {
            var room = CreateRoot("BossArena");
            AddPlatform(room.transform, new Vector2(0f, 14.5f), new Vector2(40f, 1f));
            // 1-unit-thick arena fence on the right at x = +1.7 (left edge +1.2).
            AddPlatform(room.transform, new Vector2(1.7f, 20f), new Vector2(1f, 12f));
            Physics2D.SyncTransforms();

            var origin = BaseOrigin + new Vector3(0f, 17.1f, 0f);
            var options = new SurfacePlacementOptions2D(AllGround, Solids, Solids);
            var policy = new SurfaceOffsetPolicy2D(
                heightMode: SurfaceOffsetHeightMode.PreserveOriginElevation,
                desiredOffset: 3.0f,
                preferredDirection: 1,
                maxAttempts: 8);

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, origin, SurfaceBodyFootprint2D.FromRadius(0.3f),
                options, policy, out var resolved, out var report), Is.True);
            Assert.That(report.HasLockedFloor, Is.True);
            Assert.That(resolved.x, Is.EqualTo(origin.x - 3.0f).Within(0.01f),
                "Right side is blocked by thin fence; solver must choose open left side and never tunnel.");
            Assert.That(resolved.y, Is.EqualTo(origin.y).Within(0.001f),
                "Flat thin floor must keep authored elevation without dipping downward.");
        }

        [Test]
        public void TryResolveOffset_UpwardSlope_RidesUpSlopeWithoutClipping()
        {
            var room = CreateRoot("UpwardSlope");
            var slope = new GameObject("Slope");
            slope.layer = SolidLayer;
            slope.transform.SetParent(room.transform, false);
            var poly = slope.AddComponent<PolygonCollider2D>();
            poly.SetPath(0, new[]
            {
                new Vector2(-2f, -1f),
                new Vector2(10f, -1f),
                new Vector2(10f, 4f),
                new Vector2(-2f, 0f),
            });
            Physics2D.SyncTransforms();

            // At x = 0, floor y = 0.667. Put origin 1.0 unit above floor -> y = 1.667.
            var origin = BaseOrigin + new Vector3(0f, 1.667f, 0f);
            var options = new SurfacePlacementOptions2D(Solids, Solids, Solids);
            var policy = new SurfaceOffsetPolicy2D(
                heightMode: SurfaceOffsetHeightMode.PreserveOriginElevation,
                desiredOffset: 3.0f,
                preferredDirection: 1,
                maxAttempts: 8);

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, origin, SurfaceBodyFootprint2D.FromRadius(0.3f),
                options, policy, out var resolved), Is.True);
            Assert.That(resolved.x, Is.EqualTo(origin.x + 3.0f).Within(0.01f));
            // At x = 3, floor y = 1.667; preserving 1.0 elevation yields y ~ 2.667.
            Assert.That(resolved.y - BaseOrigin.y, Is.InRange(2.55f, 2.8f));
        }

        [Test]
        public void TryResolveOffset_LargeBoxFootprint_RejectsNarrowWallGapThatSmallRadiusWouldMiss()
        {
            var room = CreateRoot("LargeBody");
            AddPlatform(room.transform, new Vector2(0f, -0.5f), new Vector2(30f, 1f));
            // Wall whose left face is at x = +3.5; origin at x = 0, desired offset +3.0 leaves only 0.5 clearance.
            AddPlatform(room.transform, new Vector2(4.0f, 3f), new Vector2(1f, 8f));
            Physics2D.SyncTransforms();

            var origin = BaseOrigin + new Vector3(0f, 2.05f, 0f);
            var options = new SurfacePlacementOptions2D(Solids, Solids, Solids);
            var policy = new SurfaceOffsetPolicy2D(
                heightMode: SurfaceOffsetHeightMode.PreserveOriginElevation,
                desiredOffset: 3.0f,
                preferredDirection: 1,
                maxAttempts: 8);

            // A 2x4 body centered at +3.0 spans x = [2.0, 4.0], intersecting the wall at x = 3.5 -> must switch to left (-3.0).
            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, origin, SurfaceBodyFootprint2D.FromBox(new Vector2(2f, 4f)),
                options, policy, out var resolved), Is.True);
            Assert.That(resolved.x, Is.EqualTo(origin.x - 3.0f).Within(0.01f));
        }

        [Test]
        public void TryResolveOffset_OriginInsideSolidWall_FailsFastWithOriginBlocked()
        {
            var room = CreateRoot("BlockedOrigin");
            AddPlatform(room.transform, Vector2.zero, new Vector2(6f, 6f));
            Physics2D.SyncTransforms();

            var options = new SurfacePlacementOptions2D(Solids, Solids, Solids);
            var policy = new SurfaceOffsetPolicy2D(desiredOffset: 2.0f, maxAttempts: 8);

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, BaseOrigin, SurfaceBodyFootprint2D.FromRadius(0.3f),
                options, policy, out var resolved, out var report), Is.False);
            Assert.That(report.FailureReason, Is.EqualTo(SurfacePlacementFailureReason.OriginBlocked));
            Assert.That(report.CandidatesTested, Is.Zero);
            Assert.That(resolved, Is.EqualTo(BaseOrigin));
        }

        [Test]
        public void TryResolveOffset_SnapToSurfaceStepped_HonorsValidatorAndNeverProjectsToOverheadPlatform()
        {
            var room = CreateRoot("OverheadOnly");
            AddPlatform(room.transform, new Vector2(0f, 2f), new Vector2(10f, 1f));
            Physics2D.SyncTransforms();

            var options = new SurfacePlacementOptions2D(Solids, allowNearbyFloorRecovery: false, allowOverheadFloorRecovery: false);
            var policy = new SurfaceOffsetPolicy2D(
                heightMode: SurfaceOffsetHeightMode.SnapToSurface,
                desiredOffset: 0f,
                minimumOffset: 0f,
                maximumDistance: 4f,
                stepSize: 2f,
                preferredDirection: 1,
                maxAttempts: 8,
                floorProbeDistance: 4f,
                upwardGroundAllowance: 0.5f,
                allowUpperHemisphereFallback: false);

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, BaseOrigin, SurfaceBodyFootprint2D.Point,
                options, policy, out _, out var report), Is.False);
            Assert.That(report.FailureReason, Is.EqualTo(SurfacePlacementFailureReason.NoFloorFound));

            // Add real floor below and occupy origin; solver should snap to floor at +step (+2.0).
            AddPlatform(room.transform, new Vector2(0f, -1.5f), new Vector2(20f, 1f));
            Physics2D.SyncTransforms();

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, BaseOrigin, SurfaceBodyFootprint2D.Point,
                options, policy, out var resolved, out _,
                candidate => Mathf.Abs(candidate.x - BaseOrigin.x) > 0.5f), Is.True);
            Assert.That(resolved.x, Is.EqualTo(BaseOrigin.x + 2f).Within(0.001f));
            Assert.That(resolved.y, Is.EqualTo(BaseOrigin.y - 1f).Within(0.001f));
        }

        [Test]
        public void TryResolveOffset_FreeClearance_StepsSymmetricallyWithoutGround()
        {
            var options = new SurfacePlacementOptions2D(default);
            var policy = new SurfaceOffsetPolicy2D(
                heightMode: SurfaceOffsetHeightMode.FreeClearance,
                desiredOffset: 0f,
                minimumOffset: 0f,
                maximumDistance: 4f,
                stepSize: 2f,
                preferredDirection: 1,
                maxAttempts: 5,
                allowUpperHemisphereFallback: false);

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, BaseOrigin, SurfaceBodyFootprint2D.Point,
                options, policy, out var first), Is.True);
            Assert.That(first, Is.EqualTo(BaseOrigin));

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, BaseOrigin, SurfaceBodyFootprint2D.Point,
                options, policy, out var second, out _,
                candidate => (candidate - (Vector2)first).sqrMagnitude >= 1f), Is.True);
            Assert.That(second.x, Is.EqualTo(BaseOrigin.x + 2f).Within(0.001f));
            Assert.That(second.y, Is.EqualTo(BaseOrigin.y).Within(0.001f));
        }

        [Test]
        public void ResolveMultipleOffsets_AllocatesMutuallySeparatedSameFloorPositions()
        {
            var room = CreateRoot("BatchArena");
            // Finite platform x in [-8, +8] (top y = 0).
            AddPlatform(room.transform, new Vector2(0f, -0.5f), new Vector2(16f, 1f));
            Physics2D.SyncTransforms();

            var origin = BaseOrigin + new Vector3(0f, 1.5f, 0f);
            var options = new SurfacePlacementOptions2D(Solids, Solids, Solids);
            var policy = new SurfaceOffsetPolicy2D(
                heightMode: SurfaceOffsetHeightMode.PreserveOriginElevation,
                desiredOffset: 2.5f,
                minimumOffset: 1.5f,
                maximumDistance: 7f,
                preferredDirection: 1,
                maxAttempts: 16,
                minimumSeparation: 2.0f);

            var results = new List<Vector3>();
            int count = SurfacePlacement2D.ResolveMultipleOffsets(
                Physics2D.defaultPhysicsScene, origin, 3,
                SurfaceBodyFootprint2D.FromRadius(0.3f), options, policy, results);

            Assert.That(count, Is.EqualTo(3));
            for (int i = 0; i < results.Count; i++)
            {
                Assert.That(results[i].x, Is.InRange(BaseOrigin.x - 8f, BaseOrigin.x + 8f));
                Assert.That(results[i].y, Is.EqualTo(origin.y).Within(0.001f));
                Assert.That(Vector2.Distance(results[i], origin), Is.GreaterThanOrEqualTo(1.99f));
                for (int j = i + 1; j < results.Count; j++)
                    Assert.That(Vector2.Distance(results[i], results[j]), Is.GreaterThanOrEqualTo(1.99f));
            }
        }

        [Test]
        public void TrySeatBoxOnSurface_SeatsHoveringAndEmbeddedBoxesAndIgnoresDistantAirborne()
        {
            var room = CreateRoot("SeatBox");
            AddPlatform(room.transform, new Vector2(0f, -0.5f), new Vector2(20f, 1f));
            var actor = new GameObject("Actor");
            created.Add(actor);
            actor.transform.position = BaseOrigin + new Vector3(0f, 1.75f, 0f);
            var box = actor.AddComponent<BoxCollider2D>();
            box.size = new Vector2(1f, 2f);
            Physics2D.SyncTransforms();

            // Hovering 0.75 above floor within maxDrop 2.0 -> drops onto floor.
            Assert.That(SurfacePlacement2D.TrySeatBoxOnSurface(
                Physics2D.defaultPhysicsScene, box, Solids, 2f, out float dropOffset), Is.True);
            Assert.That(actor.transform.position.y + dropOffset - BaseOrigin.y, Is.InRange(1f, 1.03f));

            // Distant airborne 5.0 above floor beyond maxDrop 2.0 -> untouched.
            actor.transform.position = BaseOrigin + new Vector3(0f, 6f, 0f);
            Physics2D.SyncTransforms();
            Assert.That(SurfacePlacement2D.TrySeatBoxOnSurface(
                Physics2D.defaultPhysicsScene, box, Solids, 2f, out _), Is.False);

            // Embedded inside floor -> lifts cleanly out.
            actor.transform.position = BaseOrigin + new Vector3(0f, 0.4f, 0f);
            Physics2D.SyncTransforms();
            var floorCollider = room.GetComponentInChildren<BoxCollider2D>();
            Assert.That(box.Distance(floorCollider).isOverlapped, Is.True);
            Assert.That(SurfacePlacement2D.TrySeatBoxOnSurface(
                Physics2D.defaultPhysicsScene, box, Solids, 2f, out float liftOffset), Is.True);
            Assert.That(liftOffset, Is.GreaterThan(0.55f));
            actor.transform.position += Vector3.up * liftOffset;
            Physics2D.SyncTransforms();
            var separation = box.Distance(floorCollider);
            Assert.That(separation.isOverlapped, Is.False);
            Assert.That(separation.distance, Is.InRange(0f, 0.03f));
        }

        [Test]
        public void InvalidInputs_FailClosedWithInvalidInputReport()
        {
            var options = new SurfacePlacementOptions2D(Solids);
            var invalidOrigin = new Vector3(float.NaN, 0f, 0f);

            Assert.That(SurfacePlacement2D.TryResolveSurface(
                Physics2D.defaultPhysicsScene, invalidOrigin, SurfaceBodyFootprint2D.FromBox(Vector2.one),
                options, out _, out var surfaceReport), Is.False);
            Assert.That(surfaceReport.FailureReason, Is.EqualTo(SurfacePlacementFailureReason.InvalidInput));

            Assert.That(SurfacePlacement2D.TryResolveOffset(
                Physics2D.defaultPhysicsScene, invalidOrigin, SurfaceBodyFootprint2D.Point,
                options, new SurfaceOffsetPolicy2D(), out _, out var offsetReport), Is.False);
            Assert.That(offsetReport.FailureReason, Is.EqualTo(SurfacePlacementFailureReason.InvalidInput));
        }

        private GameObject CreateRoot(string name)
        {
            var root = new GameObject(name);
            root.transform.position = BaseOrigin;
            created.Add(root);
            return root;
        }

        private static GameObject AddPlatform(Transform parent, Vector2 localPos, Vector2 size, int layer = SolidLayer)
        {
            var go = new GameObject("Platform") { layer = layer };
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.AddComponent<BoxCollider2D>().size = size;
            return go;
        }

        private static void CombinePlatforms(GameObject root, GameObject a, GameObject b)
        {
            root.layer = a.layer;
            root.AddComponent<Rigidbody2D>().bodyType = RigidbodyType2D.Static;
            var composite = root.AddComponent<CompositeCollider2D>();
            composite.geometryType = CompositeCollider2D.GeometryType.Polygons;
            a.GetComponent<BoxCollider2D>().compositeOperation = Collider2D.CompositeOperation.Merge;
            b.GetComponent<BoxCollider2D>().compositeOperation = Collider2D.CompositeOperation.Merge;
            composite.GenerateGeometry();
        }
    }
}
