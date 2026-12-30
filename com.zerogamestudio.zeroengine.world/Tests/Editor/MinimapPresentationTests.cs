using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.World.Map;
using ZeroEngine.World.WorldGraph;
using Object = UnityEngine.Object;

namespace ZeroEngine.World.Tests.Editor
{
    public sealed class MinimapPresentationTests : IWorldMapMarkerProvider
    {
        private readonly List<WorldMapMarkerDefinition> _points = new List<WorldMapMarkerDefinition>();
        private MinimapPresentation _map;
        public void CollectMarkers(List<WorldMapMarkerDefinition> results) => results.AddRange(_points);

        [SetUp]
        public void SetUp()
        {
            _points.Clear();
            _map = new MinimapPresentation(new WorldMapState("local"), new WorldMapViewportState(Vector3.zero, 10));
            _map.State.MarkerRegistry.RegisterProvider(this);
        }

        [TearDown]
        public void TearDown() => _map.Dispose();

        private static MinimapPinLayout People(int limit = 2) =>
            new MinimapPinLayout(WorldMapMarkerCategory.Npc, 40, limit, .07f, .10f, .15f, .11f);

        private void Person(string id, float x, float z, int priority = 0)
        {
            _points.Add(new WorldMapMarkerDefinition(id, WorldMapMarkerCategory.Npc, "local", "town", "", "",
                new Vector3(x, 0, z), Quaternion.identity, priority));
        }

        [Test]
        public void Layout_PreservesIdentityAndSnapshotWhileSeparatingPeopleFromOtherPins()
        {
            _map.PinLayout = People();
            Person("hidden.by.viewer", .2f, 0, 99);
            Person("regular", -4, 0);
            Person("covered", 4.1f, 0);
            Person("lead", 4, 0, 40);
            Person("under.shop", 0, 5, 51);
            Add("shop", 0, 5, -10);
            Assert.True(_map.Prepare());
            Assert.AreEqual(3, _map.Count);
            Assert.AreEqual(3, _map.Suppressed);
            Assert.AreEqual(0, _map.Overflow);
            Assert.AreEqual(.07f, _map.PinStyle(0).x);
            Assert.AreEqual(.10f, _map.PinStyle(1).x);
            Assert.AreEqual(1f, _map.PinStyle(1).y);
            Assert.AreEqual((float)WorldMapMarkerCategory.Npc, _map.Pin(1).z);
            Assert.AreEqual((float)WorldMapMarkerCategory.Shop, _map.Pin(2).z);
            var filter = new WorldMapMarkerFilter(new[] { WorldMapMarkerCategory.Npc });
            Assert.True(_map.TryBuildSnapshot(out var all, out _, filter));
            Assert.AreEqual(5, all.Markers.Count);
            Assert.True(_map.Prepare(filter));
            Assert.AreEqual(3, _map.Count);
            Assert.That(_map.Pin(2).y, Is.EqualTo(.5f).Within(.0001f));
            Assert.AreEqual(1f, _map.PinStyle(2).y);
        }

        [Test]
        public void Layout_BoundsOrdinaryPinsAndKeepsPriorityPairsUnderReorderingAndZoom()
        {
            _map.PinLayout = People(1);
            Person("a", 3, 0);
            Person("b", 0, 3);
            Person("c", -4, 0, 40);
            Person("d", -5, 0, 41);
            for (int i = 0; i < 2; i++)
            {
                Assert.True(_map.Prepare());
                Assert.AreEqual(2, _map.Count);
                Assert.That(_map.Pin(0).y, Is.EqualTo(.3f).Within(.0001f));
                Assert.That(_map.Pin(1).x, Is.EqualTo(-.5f).Within(.0001f));
                Assert.AreEqual(0f, _map.PinStyle(0).y);
                Assert.AreEqual(1f, _map.PinStyle(1).y);
                _points.Reverse();
            }
            _map.Viewport.ZoomBy(20);
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
            Assert.AreEqual(4, _map.Suppressed);
            _map.PinLayout = default;
            Assert.True(_map.Prepare());
            Assert.AreEqual(4, _map.Count);
            Assert.AreEqual(0, _map.Suppressed);
            for (int i = 0; i < 4; i++) Assert.AreEqual(Vector4.zero, _map.PinStyle(i));
            Assert.Throws<ArgumentOutOfRangeException>(() => _map.PinStyle(4));
        }

        [Test]
        public void Layout_SelectedPersonRetainsEdgeDirectionAndSelectionOverAFullCrowd()
        {
            _map.PinLayout = People(0);
            for (int i = 0; i < 50; i++) Person("person." + i, 3, 3);
            Person("target", 100, 0, 50);
            Person("behind.target", 8, 0, 100);
            _map.Viewport.SelectMarker("target");
            Assert.True(_map.Prepare());
            Assert.AreEqual(1, _map.Count);
            Assert.AreEqual(51, _map.Suppressed);
            Assert.That(_map.Pin(0).x, Is.EqualTo(MinimapPresentation.Edge).Within(.0001f));
            Assert.AreEqual(2f, _map.Pin(0).w);
            Assert.AreEqual(1f, _map.PinStyle(0).y);
            _map.Viewport.SelectMarker("person.0");
            Assert.True(_map.Prepare());
            Assert.AreEqual(2, _map.Count);
            Assert.AreEqual(1f, _map.Pin(1).w);
            Assert.AreEqual(0f, _map.PinStyle(1).y);
        }

        [Test]
        public void Layout_RejectsInvalidSpacing()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => People(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => People(MinimapPresentation.Capacity + 1));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new MinimapPinLayout(WorldMapMarkerCategory.Npc, 10, 2, .1f, .07f, .15f, .1f));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                new MinimapPinLayout(WorldMapMarkerCategory.Npc, 10, 2, .1f, .12f, float.NaN, .1f));
        }

        [Test]
        public void Batch_ResamplesAcrossVisibilityCellAndSessionChangesWithoutGhosts()
        {
            var first = _map.State;
            var next = new WorldMapState("next");
            var batch = new MinimapMarkerBatch();
            batch.BeginFrame(first);
            batch.Add("resident.1", WorldMapMarkerCategory.Npc, Vector3.right, 42);
            Assert.True(_map.Prepare());
            Assert.AreEqual(1, _map.Count);
            Assert.True(first.ApplyRuntimeLocation(new WorldGraphRuntimeLocation("local","region","cell","","",
                default, default, Quaternion.identity, default, Quaternion.identity)));
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
            batch.BeginFrame(first);
            batch.Add("resident.1", WorldMapMarkerCategory.Npc, Vector3.left * 3);
            Assert.True(_map.Prepare());
            Assert.That(_map.Pin(0).x, Is.EqualTo(-.3f).Within(.0001f));
            batch.BeginFrame(first);
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
            batch.BeginFrame(next);
            Assert.AreEqual(1, first.MarkerRegistry.Providers.Count);
            Assert.AreEqual(1, next.MarkerRegistry.Providers.Count);
            batch.Detach();
            batch.Detach();
            Assert.IsEmpty(next.MarkerRegistry.Providers);
        }

        private void Add(string id, float x, float z, int priority = 0,
            WorldMapMarkerVisibility visibility = WorldMapMarkerVisibility.Always, string graph = "local")
        {
            _points.Add(new WorldMapMarkerDefinition(id, WorldMapMarkerCategory.Shop, graph, "town", "door", "",
                new Vector3(x, 0, z), Quaternion.identity, priority, visibility));
        }

        [Test]
        public void HeadingUp_RotatesBothSnapshotAndPinsAroundMovingTarget()
        {
            Add("east", 105, -2);
            _map.SetPose(new Vector3(100, 3, -2), Vector2.right, 90);
            Assert.True(_map.Prepare());
            Assert.That(_map.Pin(0).x, Is.EqualTo(0f).Within(.0001f));
            Assert.That(_map.Pin(0).y, Is.EqualTo(.5f).Within(.0001f));
            Assert.True(_map.TryBuildSnapshot(out var snapshot, out var error), error);
            Assert.That(snapshot.Markers[0].NormalizedPosition.y, Is.EqualTo(.75f).Within(.0001f));
            _map.SetPose(Vector3.zero, Vector2.zero);
            Assert.AreEqual(Vector2.right, _map.Heading);
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
            Assert.AreEqual(1, snapshot.Markers.Count);
        }

        [Test]
        public void SelectedEdgePointer_PreservesBearingAndRespectsDiscoveryAndFilter()
        {
            Add("target", 80, -60, visibility: WorldMapMarkerVisibility.DiscoveredOnly);
            Add("outside", 7, 7);
            Add("foreign", 2, 0, graph: "other");
            Add("secret", 1, 0, visibility: WorldMapMarkerVisibility.Hidden);
            _map.Viewport.SelectMarker("target");
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
            _map.State.Discovery.VisitAnchor("door");
            Assert.True(_map.Prepare());
            Assert.AreEqual(1, _map.Count);
            Assert.That(_map.Pin(0).x, Is.EqualTo(.68f).Within(.0001f));
            Assert.That(_map.Pin(0).y, Is.EqualTo(-.51f).Within(.0001f));
            Assert.AreEqual(2, _map.Pin(0).w);
            Assert.True(_map.Prepare(new WorldMapMarkerFilter(new[] { WorldMapMarkerCategory.Enemy })));
            Assert.AreEqual(0, _map.Count);
            _map.Viewport.SelectMarker("secret");
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
        }

        [Test]
        public void Overflow_KeepsHighestPrioritiesAndSelectedPointRegardlessOfRegistrationOrder()
        {
            Add("focus", 0, 0, -10);
            for (int i = 40; i > 0; i--) Add("point." + i, .1f * i, 0, i);
            _map.Viewport.SelectMarker("focus");
            Assert.True(_map.Prepare());
            Assert.AreEqual(32, _map.Count);
            Assert.AreEqual(9, _map.Overflow);
            Assert.That(_map.Pin(0).x, Is.EqualTo(.1f).Within(.0001f));
            Assert.That(_map.Pin(30).x, Is.EqualTo(.4f).Within(.0001f));
            Assert.AreEqual(1, _map.Pin(31).w);
            _points.Reverse();
            Assert.True(_map.Prepare());
            Assert.That(_map.Pin(0).x, Is.EqualTo(.1f).Within(.0001f));
        }

        [Test]
        public void DuplicateOrInvalidFrame_ClearsLastMarkersAndRecovers()
        {
            Add("a", 1, 1);
            Assert.True(_map.Prepare());
            Add("a", 2, 2);
            Assert.False(_map.Prepare());
            Assert.That(_map.LastError, Does.Contain("Duplicate"));
            Assert.AreEqual(0, _map.Count);
            _points.RemoveAt(1);
            Add("invalid", float.NaN, 0);
            Assert.True(_map.Prepare());
            Assert.AreEqual(1, _map.Count);
            Assert.IsEmpty(_map.LastError);
            Assert.Throws<ArgumentException>(() => _map.SetPose(Vector3.zero, Vector2.right, float.NaN));
            _map.State.MarkerRegistry.UnregisterProvider(this);
            Assert.True(_map.Prepare());
            Assert.AreEqual(0, _map.Count);
        }

        [Test]
        public void Chart_ClipsRectanglesPreservesAspectAndReleasesOnlyItsOwnMaterial()
        {
            var bounds = new Bounds(new Vector3(10, 0, 5), new Vector3(20, 1, 10));
            var chart = new MinimapChart(bounds, 20, 10, Color.black);
            chart.Rect(0, 0, 4, 4, Color.white);
            var texture = chart.CreateTexture("Owned", true);
            var skin = new Material(Shader.Find("UI/Default"));
            try
            {
                Assert.Greater(texture.GetPixel(1, 1).r, .9f);
                Assert.Less(texture.GetPixel(2, 2).r, .1f);
                _map.Bind(skin, texture, bounds);
                var first = _map.Material;
                _map.Bind(skin, texture, bounds);
                Assert.True(first == null);
                _map.SetPose(bounds.center, Vector2.up);
                Assert.True(_map.Draw());
                Assert.AreEqual(new Vector4(.5f, .5f, .5f, 1f), _map.Region);
                Assert.AreNotSame(skin, _map.Material);
                _map.Dispose();
                _map.Dispose();
                Assert.True(_map.Material == null);
                Assert.True(skin && texture);
                Assert.False(_map.Prepare());
                Assert.Throws<ObjectDisposedException>(() => _map.Bind(skin, texture));
            }
            finally
            {
                Object.DestroyImmediate(texture);
                Object.DestroyImmediate(skin);
            }
        }

        [Test]
        public void Camera_NoScreenFallbackAndNoInputWhileHidden()
        {
            var root = new GameObject("Map camera", typeof(Camera));
            var camera = root.GetComponent<Camera>();
            try
            {
                _map.SetPose(new Vector3(3, 2, 5), Vector2.up);
                _map.Scroll(-1, 5);
                _map.ApplyCamera(camera, null, 30, 16);
                Assert.False(camera.enabled);
                Assert.IsNull(camera.targetTexture);
                Assert.AreEqual(15f, camera.orthographicSize);
                Assert.AreEqual(16, camera.cullingMask);
                Assert.AreEqual(new Vector3(3, 32, 5), root.transform.position);
                _map.Visible = false;
                _map.Scroll(-1, 5);
                Assert.False(_map.Prepare());
                Assert.AreEqual(15f, _map.Viewport.Zoom);
                _map.Visible = true;
                _map.Scroll(1, 1000);
                Assert.AreEqual(10f, _map.Viewport.Zoom);
                Assert.Throws<ArgumentException>(() => new MinimapChart(default, 16, 16, Color.black));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
