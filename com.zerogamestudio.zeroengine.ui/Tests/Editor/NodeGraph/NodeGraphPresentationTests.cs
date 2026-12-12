using System;
using System.Collections.Generic;
using NUnit.Framework;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using ZeroEngine.UI.NodeGraph;

namespace ZeroEngine.UI.Tests.Editor.NodeGraph
{
    public sealed class NodeGraphPresentationTests
    {
        private readonly List<GameObject> spawned = new();

        [TearDown]
        public void TearDown()
        {
            for (int i = spawned.Count - 1; i >= 0; i--)
                if (spawned[i]) UnityEngine.Object.DestroyImmediate(spawned[i]);
            spawned.Clear();
        }

        private RectTransform CreateCanvasRoot(Vector2 size)
        {
            var root = new GameObject("NodeGraphTestCanvas", typeof(RectTransform), typeof(Canvas));
            spawned.Add(root);
            var rect = (RectTransform)root.transform;
            rect.sizeDelta = size;
            return rect;
        }

        [Test]
        public void SdfSpritesCacheAssetsKeepDarkLensWellAndDisposeCleanly()
        {
            using var sprites = new NodeGraphSdfSprites();
            foreach (NodeGraphShape shape in Enum.GetValues(typeof(NodeGraphShape)))
            {
                Sprite first = sprites.GetOrCreateNodeFrame(shape);
                Sprite second = sprites.GetOrCreateNodeFrame(shape);
                Assert.That(first, Is.Not.Null);
                Assert.That(second, Is.SameAs(first));

                // Center pixel of the recessed lens well must stay strictly below 0.35 luminance.
                Color center = first.texture.GetPixel(first.texture.width / 2, first.texture.height / 2);
                Assert.That(Mathf.Max(center.r, Mathf.Max(center.g, center.b)), Is.LessThan(0.35f),
                    $"Shape {shape} well center luminance exceeded emission gate.");
                Assert.That(center.a, Is.GreaterThan(0.6f));
            }

            Sprite cap1 = sprites.GetOrCreateWhiteCapsule(32, 14f);
            Sprite cap2 = sprites.GetOrCreateWhiteCapsule(32, 14f);
            Assert.That(cap2, Is.SameAs(cap1));
            Assert.That(cap1.border.x, Is.GreaterThan(0f));

            Sprite pill = sprites.CreateGlassPill(48, 18f, 1.5f,
                new Color(0.03f, 0.06f, 0.09f, 0.86f),
                new Color(0.44f, 0.80f, 0.86f, 0.55f),
                new Color(0.74f, 0.98f, 0.96f, 0.82f));
            Assert.That(pill, Is.Not.Null);
            Assert.That(pill.border.x, Is.GreaterThan(0f));
            Assert.That(sprites.CachedAssetCount, Is.EqualTo(6));

            sprites.Dispose();
            Assert.That(sprites.CachedAssetCount, Is.EqualTo(0));
            Assert.Throws<ObjectDisposedException>(() => sprites.GetOrCreateNodeFrame(NodeGraphShape.Circle));
        }

        [Test]
        public void OpticalClickVfxEmitsGeometryForAllEventTypesAndExpires()
        {
            var root = CreateCanvasRoot(new Vector2(1280f, 720f));
            var vfx = NodeGraphOpticalClickVfx.Attach(root);

            Assert.That(vfx.raycastTarget, Is.False);
            Assert.That(vfx.rectTransform.sizeDelta, Is.EqualTo(new Vector2(4000f, 4000f)));

            using var vh = new VertexHelper();
            vfx.PopulateMesh(vh);
            Assert.That(vh.currentVertCount, Is.EqualTo(0));

            vfx.TriggerUpgrade(Vector2.zero, NodeGraphShape.Hexagon, new Vector2(90f, 90f), 1f, mastered: false);
            vfx.Advance(0.04f);
            vfx.PopulateMesh(vh);
            int normalVerts = vh.currentVertCount;
            Assert.That(normalVerts, Is.GreaterThan(100));

            vfx.ClearAll();
            vfx.TriggerUpgrade(Vector2.zero, NodeGraphShape.Hexagon, new Vector2(90f, 90f), 1f, mastered: true);
            vfx.Advance(0.04f);
            vfx.PopulateMesh(vh);
            int masteredVerts = vh.currentVertCount;
            Assert.That(masteredVerts, Is.GreaterThan(normalVerts));

            vfx.ClearAll();
            vfx.TriggerChildAwaken(new Vector2(120f, 0f), NodeGraphShape.Circle, new Vector2(90f, 90f), 0.9f, delay: 0.20f);
            vfx.Advance(0.05f);
            vfx.PopulateMesh(vh);
            Assert.That(vh.currentVertCount, Is.EqualTo(0), "Delayed child awaken should stay silent during delay.");
            for (int step = 0; step < 5; step++) vfx.Advance(0.05f);
            vfx.PopulateMesh(vh);
            Assert.That(vh.currentVertCount, Is.GreaterThan(40));

            vfx.ClearAll();
            vfx.TriggerUndo(Vector2.zero, NodeGraphShape.Diamond, new Vector2(90f, 90f), 1f);
            vfx.Advance(0.05f);
            vfx.PopulateMesh(vh);
            Assert.That(vh.currentVertCount, Is.GreaterThan(40));

            for (int step = 0; step < 12; step++) vfx.Advance(0.05f);
            Assert.That(vfx.ActiveEventCount, Is.EqualTo(0));
            vfx.PopulateMesh(vh);
            Assert.That(vh.currentVertCount, Is.EqualTo(0));
        }

        [Test]
        public void ConnectionsGraphicBuildsReciprocalEdgesRankArcsFocusReticleAndPurchaseFeedback()
        {
            var root = CreateCanvasRoot(new Vector2(1280f, 720f));
            var go = new GameObject("Connections", typeof(RectTransform), typeof(CanvasRenderer), typeof(NodeGraphConnectionsGraphic));
            go.transform.SetParent(root, false);
            var graphic = go.GetComponent<NodeGraphConnectionsGraphic>();

            Assert.That(graphic.UseDefaultEmissionMaterial(), Is.True);
            Assert.That(graphic.HasEmissionMaterial, Is.True);

            var nodesBefore = new[]
            {
                new NodeGraphNodeSnapshot("root", new Vector2(-180f, 0f), NodeGraphShape.Hexagon, scale: 1f, rank: 0, maxRank: 3, isUnlocked: true, isAffordable: true),
                new NodeGraphNodeSnapshot("mid", new Vector2(0f, 0f), NodeGraphShape.Circle, scale: 0.9f, rank: 0, maxRank: 3, isUnlocked: false),
                new NodeGraphNodeSnapshot("leaf", new Vector2(180f, 0f), NodeGraphShape.Diamond, scale: 0.9f, rank: 0, maxRank: 1, isUnlocked: false)
            };
            var edges = new[]
            {
                new NodeGraphEdgeSnapshot("root", "mid"),
                new NodeGraphEdgeSnapshot("mid", "leaf", bidirectional: true),
                new NodeGraphEdgeSnapshot("leaf", "mid", bidirectional: true)
            };

            graphic.Present(nodesBefore, edges);
            // 1 directed edge (root->mid) + 1 reciprocal pair (counts as 2 logical prerequisites on 1 shared segment).
            Assert.That(graphic.ConnectionCount, Is.EqualTo(3));
            Assert.That(graphic.RankIndicatorCount, Is.EqualTo(2));

            // Purchase root (rank 0 -> 1) and unlock mid.
            var nodesAfter = new[]
            {
                new NodeGraphNodeSnapshot("root", new Vector2(-180f, 0f), NodeGraphShape.Hexagon, scale: 1f, rank: 1, maxRank: 3, isUnlocked: true, isAffordable: true),
                new NodeGraphNodeSnapshot("mid", new Vector2(0f, 0f), NodeGraphShape.Circle, scale: 0.9f, rank: 0, maxRank: 3, isUnlocked: true, isAffordable: true),
                new NodeGraphNodeSnapshot("leaf", new Vector2(180f, 0f), NodeGraphShape.Diamond, scale: 0.9f, rank: 0, maxRank: 1, isUnlocked: false)
            };
            graphic.Present(nodesAfter, edges);
            Assert.That(graphic.PlayPurchaseFeedback("root"), Is.True);
            Assert.That(graphic.HasPurchaseFeedback, Is.True);

            graphic.AdvancePresentation(0.05f);
            graphic.AdvancePresentation(0.05f);
            Assert.That(graphic.ElapsedTime, Is.EqualTo(0.10f).Within(0.001f));

            using var vh = new VertexHelper();
            graphic.SetSuppressPurchaseArrival(false);
            graphic.PopulateMesh(vh);
            int vertsWithArrival = vh.currentVertCount;

            graphic.SetSuppressPurchaseArrival(true);
            graphic.PopulateMesh(vh);
            int vertsSuppressed = vh.currentVertCount;
            Assert.That(vertsWithArrival, Is.GreaterThan(vertsSuppressed));

            graphic.SetHighlightedNode("mid");
            for (int i = 0; i < 6; i++) graphic.AdvancePresentation(0.04f);
            Assert.That(graphic.FocusBlend, Is.EqualTo(1f).Within(0.001f));

            graphic.Clear();
            Assert.That(graphic.ConnectionCount, Is.EqualTo(0));
            Assert.That(graphic.HasPurchaseFeedback, Is.False);
        }

        [Test]
        public void StarfieldBackdropLoadsShaderDrivesClockAndExpiresPulses()
        {
            var root = CreateCanvasRoot(new Vector2(1280f, 720f));
            var backdrop = NodeGraphStarfieldBackdrop.Attach(root);

            Assert.That(backdrop.HasMaterial, Is.True);
            backdrop.SetView(new Vector2(20f, -10f), 1.15f, 1.25f);
            backdrop.SetFocusNode(true, new Vector2(100f, 50f), 1f);
            backdrop.TriggerUpgradePulse(new Vector2(100f, 50f), mastered: true);
            backdrop.TriggerResetSweep();

            Assert.That(backdrop.HasActivePulse, Is.True);
            Assert.That(backdrop.HasActiveResetSweep, Is.True);

            for (int i = 0; i < 6; i++) backdrop.Advance(0.05f);
            Assert.That(backdrop.ElapsedTime, Is.EqualTo(0.30f).Within(0.001f));
            Assert.That(backdrop.FocusStrength, Is.GreaterThan(0.8f));

            for (int i = 0; i < 16; i++) backdrop.Advance(0.05f);
            Assert.That(backdrop.HasActivePulse, Is.False);
            Assert.That(backdrop.HasActiveResetSweep, Is.False);

            backdrop.TriggerUpgradePulse(Vector2.zero, mastered: false);
            backdrop.StopPulse();
            Assert.That(backdrop.HasActivePulse, Is.False);
        }

        [Test]
        public void ZoomDockBindsViewportControllerAndUpdatesReadout()
        {
            var root = CreateCanvasRoot(new Vector2(1280f, 720f));
            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(NodeGraphViewportController));
            viewportGo.transform.SetParent(root, false);
            var viewportRect = (RectTransform)viewportGo.transform;
            viewportRect.sizeDelta = new Vector2(1200f, 640f);

            var contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(viewportRect, false);
            var contentRect = (RectTransform)contentGo.transform;

            var viewport = viewportGo.GetComponent<NodeGraphViewportController>();
            viewport.SmoothMotion = false;
            viewport.MinZoom = 0.4f;
            viewport.MaxZoom = 2.0f;
            viewport.Configure(contentRect);
            viewport.SetBounds(new Rect(-500f, -300f, 1000f, 600f));
            viewport.Fit();

            var dock = NodeGraphZoomDock.Create(root);
            Assert.That(dock.BackgroundImage.color, Is.EqualTo(Color.white));
            Assert.That(dock.ReadoutLabel.overflowMode, Is.EqualTo(TextOverflowModes.Truncate));

            dock.Bind(viewport, zoomStepFactor: 1.25f);
            Assert.That(dock.ReadoutLabel.text, Is.EqualTo("100%"));

            dock.ZoomInButton.onClick.Invoke();
            Assert.That(dock.ReadoutLabel.text, Is.EqualTo("125%"));

            dock.FitButton.onClick.Invoke();
            Assert.That(dock.ReadoutLabel.text, Is.EqualTo("100%"));
        }
    }
}
