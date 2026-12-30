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
    public sealed class MinimapNavigationTests : IWorldMapMarkerProvider
    {
        private sealed class Surface : MinimapSurface
        {
            protected override bool OutputReady => true;
            protected override void SetOutput(Texture texture, Material material) { }
            protected override void SetOutputVisible(bool visible) { }
            public void Tick() => LateUpdate();
        }

        private readonly List<WorldMapMarkerDefinition> _points = new List<WorldMapMarkerDefinition>();
        private readonly Rect _safe = new Rect(.1f, .1f, .8f, .8f);
        private readonly Vector3 _inView = new Vector3(.4f,.6f,3);
        private GameObject _go;
        private Surface _surface;
        private Material _skin;
        private MinimapNavigation _nav;
        private MinimapPresentation _map;
        private WorldMapState State => _map.State;
        private static int Rank(WorldMapMarkerDefinition m) => m.Category == WorldMapMarkerCategory.Quest ? 2 : 1;

        [SetUp]
        public void SetUp()
        {
            _map = new MinimapPresentation(new WorldMapState("zone"), new WorldMapViewportState(Vector3.zero, 14));
            State.MarkerRegistry.RegisterProvider(this);
            Enter("hill");
            _go = new GameObject("Dial");
            _surface = _go.AddComponent<Surface>();
            _skin = new Material(Shader.Find("UI/Default"));
            using var data = new SerializedObject(_surface);
            data.FindProperty("_skin").objectReferenceValue = _skin;
            data.ApplyModifiedPropertiesWithoutUndo();
            _surface.BindChart(_map, Texture2D.whiteTexture, new Bounds(default, new Vector3(80,1,80)));
            _surface.Tick();
            _nav = new MinimapNavigation(_surface, "map.pin");
        }

        [TearDown]
        public void TearDown()
        {
            _nav?.Dispose();
            if (_go) Object.DestroyImmediate(_go);
            _map?.Dispose();
            if (_skin) Object.DestroyImmediate(_skin);
            _points.Clear();
        }

        public void CollectMarkers(List<WorldMapMarkerDefinition> results) => results.AddRange(_points);

        private void Enter(string cell)
        {
            Assert.True(State.ApplyRuntimeLocation(new WorldGraphRuntimeLocation("zone","region",cell,"","",
                default, default, Quaternion.identity, default, Quaternion.identity)));
        }

        private void Add(string id, float x, WorldMapMarkerCategory kind = WorldMapMarkerCategory.Quest,
            string cell = "hill", string graph = "zone", WorldMapMarkerVisibility visibility = WorldMapMarkerVisibility.Always)
        {
            _points.Add(new WorldMapMarkerDefinition(id, kind, graph, cell, "", "", new Vector3(x, 0, 0),
                Quaternion.identity, 1, visibility));
        }

        [Test]
        public void DialRejectsCornersAndInvertsRotationAroundTheActualCentre()
        {
            var rect = new Rect(-20, 90, 300, 200);
            Assert.False(MinimapDial.TryGetPoint(rect, new Vector2(229,289), out _));
            Assert.False(MinimapDial.TryGetPoint(rect, new Vector2(230,190), out _, .96f));
            Assert.False(MinimapDial.TryGetPoint(default, default, out _));
            Assert.False(MinimapDial.TryGetPoint(rect, new Vector2(float.NaN, 190), out _));
            Assert.True(MinimapDial.TryGetPoint(rect, new Vector2(178, 214), out var dial, .96f));
            Assert.AreEqual(new Vector2(.5f, .25f), dial);
            var centre = new Vector3(100, 9, -20);
            foreach (float yaw in new[] { 0f, 90f, 179f, -30f })
            {
                _map.SetPose(centre, Vector2.up, yaw);
                Assert.True(_surface.TryWorldPoint(dial, out var world));
                Assert.AreEqual(centre.y, world.y);
                Assert.True(_map.Viewport.TryWorldToNormalized(world, out var uv));
                Assert.Less(Vector2.Distance(dial, uv * 2 - Vector2.one), .0001f);
            }
            Assert.False(_surface.TryWorldPoint(Vector2.one, out _));
            Assert.False(_surface.TryWorldPoint(new Vector2(float.NaN,0), out _));
            _map.Visible = false;
            Assert.False(_surface.TryWorldPoint(default, out _));
        }

        [Test]
        public void ZoomAccumulatesReversesAndRespectsTheDirectOwner()
        {
            var view = new WorldMapViewportState(default, 14, 10, 20);
            var zoom = new MinimapZoom();
            Assert.True(zoom.Tick(view, 120, 2, .16f, .04f));
            Assert.That(view.Zoom, Is.InRange(12.001f,13.999f));
            zoom.Tick(view, 120, 2, .16f, .01f);
            zoom.Tick(view, 120, 2, .16f, .03f);
            zoom.Tick(view, -120, 2, .16f, .03f);
            zoom.Tick(view, 0, 2, .16f, .2f);
            Assert.AreEqual(12, view.Zoom);
            Assert.False(zoom.Moving);
            zoom.Tick(view, 1, 2, .16f, .03f);
            view.SetZoom(18);
            Assert.False(zoom.Tick(view, 0, 2, .16f, .1f));
            Assert.AreEqual(18,view.Zoom);
            Assert.False(zoom.Tick(view, float.NaN, 2, 0, 1));
            Assert.True(zoom.Tick(view, -1, 5, 0, 0));
            Assert.AreEqual(20, view.Zoom);
            Assert.False(zoom.Tick(view, -1, 5, 0, 0));
        }

        [Test]
        public void SelectionUsesVisibilityAndCurrentScopeBeforeRanking()
        {
            Add("z", 4, visibility: WorldMapMarkerVisibility.Hidden);
            Add("y", 4, cell: "other");
            Add("x", 4, graph: "other");
            Add("w", 4, visibility: WorldMapMarkerVisibility.DiscoveredOnly, cell: "missing");
            Add("v", float.NaN);
            Add("shop", 8, WorldMapMarkerCategory.Shop);
            Add("a", 12);
            Assert.True(_nav.Refresh(default, 1, Rank));
            Assert.AreEqual("a", _nav.Target.MarkerId);
            _surface.SetMarkerFilter(new[] {WorldMapMarkerCategory.Shop});
            Assert.True(_nav.Refresh(default, 1, Rank));
            Assert.AreEqual("shop", _nav.Target.MarkerId);
            _surface.SelectMarker("z");
            Assert.True(_nav.Refresh(default, 1, Rank));
            Assert.False(_nav.Target.IsValid);
            _nav.Reset();
            Assert.AreEqual("z", _surface.SelectedMarkerId);
        }

        [Test]
        public void PinDoesNotPersistOrSurviveLocationChange()
        {
            _nav.Refresh(default,1,Rank);
            Assert.False(_nav.TogglePin(Vector2.one));
            Assert.True(_nav.TogglePin(Vector2.right*.5f));
            Assert.AreEqual(2,State.MarkerRegistry.Providers.Count);
            Assert.True(_nav.Refresh(default,1,Rank));
            Assert.AreEqual(7f,_nav.Target.WorldPosition.x);
            Assert.AreEqual("map.pin",_surface.SelectedMarkerId);
            Assert.True(_nav.TogglePin(default));
            Assert.False(_nav.HasPin);
            Assert.AreEqual(1,State.MarkerRegistry.Providers.Count);
            _nav.Refresh(default,1,Rank);
            Assert.True(_nav.TogglePin(Vector2.up*.5f));
            _nav.Refresh(new Vector3(0,40,7),1,Rank);
            Assert.False(_nav.HasPin);
            Assert.True(_nav.TogglePin(Vector2.right));
            _nav.Refresh(default,1,Rank);
            Enter("street");
            Assert.False(_nav.HasPin);
            Assert.True(_nav.Refresh(default,1,Rank));
            Assert.IsEmpty(_surface.SelectedMarkerId);
            Assert.False(_nav.Target.IsValid);
            Assert.AreEqual(1, State.MarkerRegistry.Providers.Count);
            _nav.Dispose();
            Assert.False(_nav.TogglePin(default));
            Assert.False(_nav.Refresh(default,1,Rank));
        }

        [Test]
        public void OnlyOneCueAndNoFlickerAtBoundary()
        {
            MinimapCue Tick(float x, Vector3 screen) => _nav.Evaluate(new Vector3(x,0,0),screen,_safe,8,2);
            _nav.Refresh(default, 1, Rank);
            Assert.AreEqual(MinimapCue.Hidden,Tick(0,_inView));
            _nav.ToggleMap();
            Assert.AreEqual(MinimapCue.Map,Tick(0,_inView));
            _nav.Suspend();
            Add("gate", 0);
            _nav.Refresh(default, 1, Rank);
            Assert.AreEqual(MinimapCue.Map,Tick(13,_inView));
            _nav.ToggleMap();
            Assert.AreEqual(MinimapCue.Hidden,Tick(13,_inView));
            Assert.AreEqual(MinimapCue.World,Tick(7,_inView));
            Assert.AreEqual(MinimapCue.World,Tick(9,_inView));
            Assert.AreEqual(MinimapCue.Hidden,Tick(11,_inView));
            _points.Clear();
            Add("dock",0);
            _nav.Refresh(default, 1, Rank);
            Assert.AreEqual(MinimapCue.Map,Tick(7,new Vector3(.95f,.5f,1)));
            Assert.AreEqual(MinimapCue.Map,Tick(7,new Vector3(.3f,.5f,-1)));
            Assert.AreEqual(MinimapCue.World,Tick(7,_inView));
            _nav.ToggleMap();
            Assert.AreEqual(MinimapCue.Map,Tick(7,_inView));
            _nav.ToggleMap();
            Assert.AreEqual(MinimapCue.World,Tick(7,_inView));
        }

        [Test]
        public void PersistentDialSurvivesNearbyTargetsAndDoesNotNeedAMarker()
        {
            Assert.AreEqual(MinimapDisplayMode.Automatic, _nav.DisplayMode);
            _nav.DisplayMode = MinimapDisplayMode.Persistent;
            Assert.True(_nav.Refresh(default, 1, Rank));
            Assert.AreEqual(MinimapCue.Map, _nav.Evaluate(default, default, _safe, 8, 2));
            Assert.True(_nav.MapVisible);
            Assert.False(_nav.DetailsVisible || _nav.WorldCueVisible);
            Add("bridge", 4);
            Assert.True(_nav.Refresh(default, 1, Rank));
            Assert.AreEqual(MinimapCue.MapAndWorld, _nav.Evaluate(default, _inView, _safe, 8, 2));
            Assert.True(_nav.MapVisible && _nav.WorldCueVisible);
            _nav.ToggleMap();
            _nav.Evaluate(default, _inView, _safe, 8, 2);
            Assert.True(_nav.DetailsVisible && _nav.MapVisible && _nav.WorldCueVisible);
            _nav.ToggleMap();
            _nav.Evaluate(default, default, _safe, 8, 2);
            Assert.False(_nav.DetailsVisible || _nav.WorldCueVisible);
            Assert.True(_nav.MapVisible);
            _points.Clear();
            Assert.True(_nav.Refresh(default, 1, Rank));
            Assert.AreEqual(MinimapCue.Map, _nav.Evaluate(default, _inView, _safe, 8, 2));
        }

        [Test]
        public void HiddenDialNeverOpensForATargetAndKeepsWorldCues()
        {
            _nav.DisplayMode = MinimapDisplayMode.Hidden;
            Add("gate", 12);
            _nav.Refresh(default, 1, Rank);
            Assert.AreEqual(MinimapCue.Hidden, _nav.Evaluate(default, _inView, _safe, 8, 2));
            var close = new Vector3(7, 0, 0);
            Assert.AreEqual(MinimapCue.World, _nav.Evaluate(close, _inView, _safe, 8, 2));
            Assert.True(_nav.WorldCueVisible);
            Assert.False(_nav.MapVisible);
            _nav.ToggleMap();
            _nav.Evaluate(close, _inView, _safe, 8, 2);
            Assert.True(_nav.DetailsVisible && _nav.MapVisible);
            _nav.ToggleMap();
            Assert.AreEqual(MinimapCue.World, _nav.Evaluate(close, _inView, _safe, 8, 2));
            Assert.False(_nav.DetailsVisible || _nav.MapVisible);
        }

        [TestCase(MinimapDisplayMode.Persistent, true)]
        [TestCase(MinimapDisplayMode.Hidden, false)]
        public void SuspendAndRebindRestorePreferenceButNotDetails(MinimapDisplayMode mode, bool visible)
        {
            _nav.DisplayMode = mode;
            _nav.Refresh(default, 1, Rank);
            _nav.ToggleMap();
            _nav.Evaluate(default, default, _safe, 8, 2);
            Assert.True(_nav.DetailsVisible);
            _nav.Suspend();
            Assert.False(_nav.WorldCueVisible || _nav.MapVisible || _nav.DetailsVisible);
            _nav.Evaluate(default, default, _safe, 8, 2);
            Assert.AreEqual(visible, _nav.MapVisible);
            Assert.False(_nav.DetailsVisible);
            _nav.ToggleMap();
            Enter("dock");
            _nav.Refresh(default, 1, Rank);
            _nav.Evaluate(default, default, _safe, 8, 2);
            Assert.AreEqual(mode, _nav.DisplayMode);
            Assert.AreEqual(visible, _nav.MapVisible);
            Assert.False(_nav.DetailsVisible);
            _nav.Dispose();
            Assert.AreEqual(MinimapCue.Hidden, _nav.Evaluate(default, _inView, _safe, 8, 2));
            Assert.False(_nav.MapVisible || _nav.WorldCueVisible || _nav.DetailsVisible);
        }

        [Test]
        public void PolicySwitchRestoresBaselineWithoutClearingAPin()
        {
            _nav.Refresh(default, 1, Rank);
            Assert.True(_nav.TogglePin(Vector2.right * .7f));
            _nav.Refresh(default, 1, Rank);
            _nav.DisplayMode = MinimapDisplayMode.Persistent;
            _nav.ToggleMap();
            _nav.DisplayMode = MinimapDisplayMode.Persistent;
            _nav.Evaluate(default, default, _safe, 8, 2);
            Assert.True(_nav.DetailsVisible);
            _nav.DisplayMode = MinimapDisplayMode.Hidden;
            _nav.Evaluate(default, default, _safe, 8, 2);
            Assert.False(_nav.MapVisible || _nav.DetailsVisible);
            Assert.True(_nav.HasPin);
            _nav.DisplayMode = MinimapDisplayMode.Automatic;
            Assert.AreEqual(MinimapCue.Map, _nav.Evaluate(default, default, _safe, 8, 2));
        }

        [Test]
        public void DuplicateWaypointRegistrationReleasesOnlyTheTemporaryPin()
        {
            _nav.Refresh(default,1,Rank);
            Assert.True(_nav.TogglePin(Vector2.right * .5f));
            Add("map.pin",9);
            Assert.False(_nav.Refresh(default,1,Rank));
            Assert.False(_nav.HasPin);
            Assert.AreEqual(1,State.MarkerRegistry.Providers.Count);
            Assert.True(_nav.Refresh(default,1,Rank));
            Assert.AreEqual(9,_nav.Target.WorldPosition.x);
            Assert.False(_nav.TogglePin(Vector2.up));
        }

        [Test]
        public void InvalidRegistryOrBorrowedSelectionCannotLeak()
        {
            Add("old",12);
            Assert.True(_nav.Refresh(default,1,Rank));
            Add("old",1);
            Assert.False(_nav.Refresh(default,1,Rank));
            Assert.IsNotEmpty(_nav.LastError);
            Assert.IsEmpty(_surface.SelectedMarkerId);
            Assert.False(_nav.Target.IsValid);
            _points.Clear();
            Add("valid",4);
            _surface.SelectMarker("valid");
            Assert.True(_nav.Refresh(default,1,Rank));
            Assert.False(_nav.TogglePin(default));
            _nav.Dispose();
            Assert.AreEqual("valid",_surface.SelectedMarkerId);
        }
    }
}
