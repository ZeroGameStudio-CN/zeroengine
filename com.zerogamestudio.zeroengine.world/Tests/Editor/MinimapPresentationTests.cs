using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.World.Map;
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
