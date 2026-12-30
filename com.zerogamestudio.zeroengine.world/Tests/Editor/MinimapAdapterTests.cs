using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.World.Map;
using ZeroEngine.World.WorldGraph;
using Object = UnityEngine.Object;

namespace ZeroEngine.World.Tests.Editor
{
    public sealed class MinimapAdapterTests
    {
        private sealed class Pin : MinimapSceneMarker
        {
            protected override string IdPrefix => "map";
            protected override WorldMapMarkerCategory Category => WorldMapMarkerCategory.Shop;
        }

        private sealed class Anchor : MonoBehaviour, IMinimapAnchor
        {
            public string AnchorId { get; set; }
            public string DisplayName => "Temple";
        }

        private sealed class Feed : MinimapCameraSource, IWorldMapMarkerProvider
        {
            public readonly WorldMapState Session = new WorldMapState();
            protected override WorldMapState ResolveState() => Session;
            protected override IWorldMapMarkerProvider CreateProvider() => this;
            public void CollectMarkers(List<WorldMapMarkerDefinition> items) { }
            public void End() => ResetSession();
        }

        private sealed class Surface : MinimapSurface
        {
            public Feed Source;
            public Material Skin;
            public float Delta;
            protected override bool OutputReady => true;
            protected override float ReadScroll() => Delta;
            protected override MinimapCameraSource ResolveSource() => Source;
            protected override void SetOutput(Texture texture, Material material) => Skin = material;
            protected override void SetOutputVisible(bool visible) { }
            public void Tick() => LateUpdate();
            public void Hide() => OnDisable();
        }

        [Test]
        public void SceneMarker_ReusesAnExplicitAnchorAndTracksLiveMovement()
        {
            var go = new GameObject("Building");
            try
            {
                var anchor = go.AddComponent<Anchor>();
                anchor.AnchorId = "town.temple";
                var pin = go.AddComponent<Pin>();
                var set = new MinimapMarkerSet<Pin>();
                set.Register(pin);
                set.Register(pin);
                var list = new List<WorldMapMarkerDefinition>();
                Assert.True(set.TryCollect(list, out var error), error);
                Assert.AreEqual(1, list.Count);
                Assert.AreEqual(WorldMapStableIdUtility.CreateStableId("map", anchor.AnchorId), list[0].MarkerId);
                Assert.AreEqual("Temple", list[0].Label);
                go.transform.position = Vector3.right;
                anchor.AnchorId = "town.west";
                pin.InvalidateIdentity();
                Assert.True(set.TryCollect(list, out error), error);
                Assert.AreEqual("town.west", list[0].AnchorId);
                Assert.AreEqual(Vector3.right, list[0].WorldPosition);
                set.Unregister(pin);
                Assert.True(set.TryCollect(list, out error), error);
                Assert.IsEmpty(list);
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void ResetSession_DoesNotAccumulateProvidersOrStealAnExistingRegistration()
        {
            var go = new GameObject("Map");
            var feed = go.AddComponent<Feed>();
            try
            {
                var registry = feed.Session.MarkerRegistry;
                feed.SetZoom(5);
                Assert.That(feed.ViewportState.Zoom, Is.EqualTo(10f));
                Assert.That(registry.Providers.Count, Is.EqualTo(1));
                feed.End();
                feed.End();
                Assert.IsEmpty(registry.Providers);
                registry.RegisterProvider(feed);
                feed.ZoomOut();
                feed.End();
                Assert.That(registry.Providers.Count, Is.EqualTo(1));
            }
            finally { Object.DestroyImmediate(go); }
        }

        [Test]
        public void ChartSkipsLiveSource_AndKeepsIndependentFilterSelectionAndZoom()
        {
            var go = new GameObject("Borrowed chart");
            var template = new Material(Shader.Find("UI/Default"));
            using var map = new MinimapPresentation(new WorldMapState(), new WorldMapViewportState(Vector3.zero));
            try
            {
                var view = go.AddComponent<Surface>();
                var so = new SerializedObject(view);
                so.FindProperty("_skin").objectReferenceValue = template;
                so.ApplyModifiedPropertiesWithoutUndo();
                view.BindChart(map, Texture2D.whiteTexture, new Bounds(Vector3.zero, new Vector3(60, 1, 60)));
                view.Delta = 1;
                view.SelectMarker("port");
                view.Tick();
                Assert.True(view.IsDrawing);
                Assert.AreSame(map.Material, view.Skin);
                Assert.AreEqual("port", view.LastSnapshot.SelectedMarkerId);
                Assert.AreEqual(25f, map.Viewport.Zoom);
                map.Visible = false;
                view.Tick();
                Assert.False(view.IsDrawing);
                Assert.AreEqual(25f, map.Viewport.Zoom);
                view.Hide();
                Assert.True(map.Material);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void OptionsUpdateChartInPlaceWithoutOwningItsPose()
        {
            var go = new GameObject("Chart tuning");
            var template = new Material(Shader.Find("UI/Default"));
            using var map = new MinimapPresentation(new WorldMapState(), new WorldMapViewportState(Vector3.zero, 27));
            try
            {
                var view = go.AddComponent<Surface>();
                using var data = new SerializedObject(view);
                data.FindProperty("_skin").objectReferenceValue = template;
                data.ApplyModifiedPropertiesWithoutUndo();
                view.BindChart(map, Texture2D.whiteTexture, new Bounds(default, new Vector3(60, 1, 60)));
                view.SelectMarker("temple");
                var material = map.Material;
                var layout = new MinimapPinLayout(WorldMapMarkerCategory.Npc, 2, 7, .05f, .09f, .12f, .11f);
                view.ApplyOptions(new MinimapViewOptions(layout, false, 4, 0, 15, 10, 20, true));
                view.Delta = 1;
                view.Tick();
                Assert.AreSame(material, view.Skin);
                Assert.AreEqual(7, map.PinLayout.OrdinaryLimit);
                Assert.AreEqual(27, map.Viewport.Zoom);
                Assert.AreEqual(100, map.Viewport.MaxZoom);
                Assert.AreEqual("temple", map.Viewport.SelectedMarkerId);
                view.ApplyOptions(new MinimapViewOptions(default, true, 4, 0, 15, 10, 20));
                view.Tick();
                Assert.AreEqual(23, map.Viewport.Zoom);
                Assert.False(map.PinLayout.Enabled);
                Assert.AreSame(material, map.Material);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(template);
            }
        }

        [Test]
        public void LiveZoomSurvivesRestylingAndRespectsNewBounds()
        {
            var go = new GameObject("Live tuning");
            var cameraObject = new GameObject("Live feed");
            var template = new Material(Shader.Find("UI/Default"));
            var output = new RenderTexture(16, 16, 0);
            try
            {
                var camera = cameraObject.AddComponent<Camera>();
                var feed = cameraObject.AddComponent<Feed>();
                using var source = new SerializedObject(feed);
                source.FindProperty("_minimapCamera").objectReferenceValue = camera;
                source.FindProperty("_renderTexture").objectReferenceValue = output;
                source.FindProperty("_followPlayer").boolValue = false;
                source.ApplyModifiedPropertiesWithoutUndo();
                var view = go.AddComponent<Surface>();
                using var data = new SerializedObject(view);
                data.FindProperty("_skin").objectReferenceValue = template;
                data.ApplyModifiedPropertiesWithoutUndo();
                view.Source = feed;
                view.ApplyOptions(new MinimapViewOptions(default, true, 2, .3f, 14, 10, 32));
                view.Tick();
                Assert.AreEqual(14, feed.ViewportState.Zoom);
                feed.SetZoom(25);
                view.ApplyOptions(new MinimapViewOptions(default, false, 1, .15f, 14, 10, 32));
                view.Tick();
                Assert.AreEqual(25, feed.ViewportState.Zoom);
                view.ApplyOptions(new MinimapViewOptions(default, true, 1, .15f, 14, 10, 19));
                view.Tick();
                Assert.AreEqual(19, feed.ViewportState.Zoom);
                view.ApplyOptions(new MinimapViewOptions(default, true, 1, .15f, 16, 10, 19));
                view.Tick();
                Assert.AreEqual(16, camera.orthographicSize);
                Assert.AreEqual(1, feed.Session.MarkerRegistry.Providers.Count);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(cameraObject);
                Object.DestroyImmediate(template);
                Object.DestroyImmediate(output);
            }
        }

        [Test]
        public void InvalidOptionsNeverReplaceWorkingSettings()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new MinimapViewOptions(default, true, 0, 0, 12, 10, 24));
            Assert.Throws<ArgumentOutOfRangeException>(() => new MinimapViewOptions(default, true, 2, float.NaN, 12, 10, 24));
            Assert.Throws<ArgumentOutOfRangeException>(() => new MinimapViewOptions(default, true, 2, 0, 25, 10, 24));
        }

        [Test]
        public void ProjectionCopiesOnlyCommittedCellAndNeverMutatesDiscovery()
        {
            var graph = ScriptableObject.CreateInstance<WorldGraphSO>();
            using var projection = new MinimapWorldProjection();
            var source = new WorldMapState();
            try
            {
                var cell = new WorldCellDefinition("village", "Village", WorldCellKind.Outdoor, "Town",
                    WorldCellLayer.All, 1, new[] {
                        new WorldAnchorDefinition("gate", "Gate", WorldAnchorKind.Door, Vector3.right, Vector3.forward),
                        new WorldAnchorDefinition("dock", "Dock", WorldAnchorKind.Portal, Vector3.left, Vector3.forward)
                    }, Array.Empty<WorldStreamingBoundaryDefinition>());
                graph.ConfigureForTests("region", new[] { new WorldRegionDefinition("west", "West", new[] { cell }) },
                    Array.Empty<WorldTravelLinkDefinition>(), Array.Empty<WorldFastTravelNodeDefinition>());
                source.ApplyRuntimeLocation(new WorldGraphRuntimeLocation("region","west","village","gate","",
                    default, default, Quaternion.identity, default, Quaternion.identity));
                WorldMapMarkerCategory? Pick(WorldAnchorDefinition anchor, bool visited) =>
                    visited ? WorldMapMarkerCategory.Portal : (WorldMapMarkerCategory?)null;
                projection.Refresh(graph, source, "travel", Pick);
                var pins = new List<WorldMapMarkerDefinition>();
                projection.CollectMarkers(pins);
                Assert.AreEqual(1, pins.Count);
                Assert.AreEqual("gate", pins[0].AnchorId);
                projection.State.Discovery.VisitAnchor("dock");
                Assert.False(source.Discovery.IsAnchorVisited("dock"));
                Assert.Throws<ArgumentException>(() => MinimapWorldProjection.Copy(graph, source, source, pins, "travel", Pick));
                projection.Refresh(null, null, "travel", Pick);
                Assert.IsEmpty(projection.State.ActiveCellId);
                Assert.IsEmpty(projection.State.WorldGraphId);
                Assert.AreEqual(0, projection.State.Discovery.VisitedAnchorCount);
            }
            finally { Object.DestroyImmediate(graph); }
        }
    }
}
