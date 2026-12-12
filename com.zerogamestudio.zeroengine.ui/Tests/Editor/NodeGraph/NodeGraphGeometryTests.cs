using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.UI.NodeGraph;

namespace ZeroEngine.UI.Tests.Editor.NodeGraph
{
    public sealed class NodeGraphGeometryTests
    {
        [TestCase(NodeGraphShape.Circle, 100f, 1f, 1f, 0f, 47f)]
        [TestCase(NodeGraphShape.Circle, 100f, 1f, 0f, 1f, 47f)]
        [TestCase(NodeGraphShape.Rectangle, 100f, 1f, 1f, 0f, 47f)]
        [TestCase(NodeGraphShape.Diamond, 100f, 1f, 1f, 0f, 47f)]
        [TestCase(NodeGraphShape.Hexagon, 100f, 1f, 1f, 0f, 40.5f)]
        public void BoundaryDistanceMatchesExpectedShapeRadius(
            NodeGraphShape shape, float side, float scale, float dx, float dy, float expected)
        {
            float distance = NodeGraphGeometry.BoundaryDistance(shape, new Vector2(side, side), scale, new Vector2(dx, dy).normalized);
            Assert.That(distance, Is.EqualTo(expected).Within(0.05f));
        }

        [Test]
        public void BoundaryDistanceHandlesZeroDirectionAndScaleClamping()
        {
            Assert.That(NodeGraphGeometry.BoundaryDistance(NodeGraphShape.Circle, new Vector2(90f, 90f), 1f, Vector2.zero), Is.EqualTo(0f));
            float minClamped = NodeGraphGeometry.BoundaryDistance(NodeGraphShape.Circle, new Vector2(10f, 10f), 0.01f, Vector2.right);
            float explicitMin = NodeGraphGeometry.BoundaryDistance(NodeGraphShape.Circle, new Vector2(24f, 24f), 0.25f, Vector2.right);
            Assert.That(minClamped, Is.EqualTo(explicitMin).Within(0.001f));
        }

        [Test]
        public void TryCurveTrimsEndpointsAndRespectsZeroCurvature()
        {
            var from = new Vector2(-120f, 0f);
            var to = new Vector2(120f, 0f);
            bool ok = NodeGraphGeometry.TryCurve(
                from, NodeGraphShape.Hexagon, new Vector2(90f, 90f), 1f,
                to, NodeGraphShape.Circle, new Vector2(90f, 90f), 1f,
                curve: 0f,
                out var start, out var control, out var tip);

            Assert.That(ok, Is.True);
            Assert.That(start.x, Is.GreaterThan(from.x + 35f));
            Assert.That(tip.x, Is.LessThan(to.x - 40f));
            Assert.That(control.y, Is.EqualTo(0f).Within(0.001f));
            Assert.That(Vector2.Distance(control, (start + tip) * 0.5f), Is.LessThan(0.001f));
        }

        [Test]
        public void TryCurveRejectsOverlappingNodes()
        {
            bool ok = NodeGraphGeometry.TryCurve(
                Vector2.zero, NodeGraphShape.Circle, new Vector2(90f, 90f), 1f,
                new Vector2(20f, 0f), NodeGraphShape.Circle, new Vector2(90f, 90f), 1f,
                curve: 0.06f,
                out _, out _, out _);

            Assert.That(ok, Is.False);
        }

        [Test]
        public void ComputeBoundsCoversNodesAndExtraFrame()
        {
            var empty = NodeGraphGeometry.ComputeBounds(new List<NodeGraphNodeSnapshot>());
            Assert.That(empty.size, Is.EqualTo(new Vector2(100f, 100f)));

            var nodes = new[]
            {
                new NodeGraphNodeSnapshot("A", new Vector2(-100f, -50f), NodeGraphShape.Circle, new Vector2(80f, 80f), 1f),
                new NodeGraphNodeSnapshot("B", new Vector2(200f, 100f), NodeGraphShape.Hexagon, new Vector2(100f, 100f), 1f)
            };
            Rect bounds = NodeGraphGeometry.ComputeBounds(nodes, new Rect(-250f, -150f, 100f, 50f));
            Assert.That(bounds.xMin, Is.EqualTo(-250f).Within(0.001f));
            Assert.That(bounds.yMin, Is.EqualTo(-150f).Within(0.001f));
            Assert.That(bounds.xMax, Is.EqualTo(250f).Within(0.001f));
            Assert.That(bounds.yMax, Is.EqualTo(150f).Within(0.001f));
        }

        [Test]
        public void ZoomAroundPreservesCursorGraphAnchor()
        {
            var pan = new Vector2(40f, -25f);
            var cursor = new Vector2(180f, 95f);
            const float fromZoom = 0.8f;
            const float toZoom = 1.45f;

            Vector2 graphUnderCursorBefore = (cursor - pan) / fromZoom;
            Vector2 nextPan = NodeGraphViewportMotion.ZoomAround(pan, cursor, fromZoom, toZoom);
            Vector2 graphUnderCursorAfter = (cursor - nextPan) / toZoom;

            Assert.That(graphUnderCursorAfter.x, Is.EqualTo(graphUnderCursorBefore.x).Within(0.001f));
            Assert.That(graphUnderCursorAfter.y, Is.EqualTo(graphUnderCursorBefore.y).Within(0.001f));
        }

        [Test]
        public void ClampPanCentersSmallContentAndBoundsLargeContent()
        {
            var viewport = new Rect(-400f, -300f, 800f, 600f);
            var smallBounds = new Rect(-100f, -80f, 200f, 160f);
            Vector2 centered = NodeGraphViewportMotion.ClampPan(new Vector2(300f, -200f), viewport, smallBounds, 1f, 48f);
            Assert.That(centered.x, Is.EqualTo(0f).Within(0.001f));
            Assert.That(centered.y, Is.EqualTo(0f).Within(0.001f));

            var largeBounds = new Rect(-1000f, -800f, 2000f, 1600f);
            Vector2 clamped = NodeGraphViewportMotion.ClampPan(new Vector2(5000f, -5000f), viewport, largeBounds, 1f, 50f);
            Assert.That(clamped.x, Is.EqualTo(650f).Within(0.001f));
            Assert.That(clamped.y, Is.EqualTo(-550f).Within(0.001f));
        }

        [Test]
        public void ComputeFittedZoomRespectsMinZoomUnlessOverviewAllowsLower()
        {
            var hugeBounds = new Rect(-2000f, -2000f, 4000f, 4000f);
            float standard = NodeGraphViewportMotion.ComputeFittedZoom(
                new Vector2(800f, 600f), hugeBounds, edgePadding: 40f, minZoom: 0.4f, maxZoom: 2f,
                presentationScale: 1f, allowBelowMinForOverview: false);
            float overview = NodeGraphViewportMotion.ComputeFittedZoom(
                new Vector2(800f, 600f), hugeBounds, edgePadding: 40f, minZoom: 0.4f, maxZoom: 2f,
                presentationScale: 1f, allowBelowMinForOverview: true);

            Assert.That(standard, Is.EqualTo(0.4f).Within(0.001f));
            Assert.That(overview, Is.LessThan(0.2f));
            Assert.That(overview, Is.GreaterThan(0.05f));
        }

        [Test]
        public void SmoothStep01MatchesHlslAscendingAndDescendingEdges()
        {
            Assert.That(NodeGraphGeometry.SmoothStep01(0.2f, 0.8f, 0.1f), Is.EqualTo(0f).Within(0.0001f));
            Assert.That(NodeGraphGeometry.SmoothStep01(0.2f, 0.8f, 0.5f), Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(NodeGraphGeometry.SmoothStep01(0.2f, 0.8f, 0.9f), Is.EqualTo(1f).Within(0.0001f));
            Assert.That(NodeGraphGeometry.SmoothStep01(0.8f, 0.2f, 0.9f), Is.EqualTo(0f).Within(0.0001f));
            Assert.That(NodeGraphGeometry.SmoothStep01(0.8f, 0.2f, 0.5f), Is.EqualTo(0.5f).Within(0.0001f));
            Assert.That(NodeGraphGeometry.SmoothStep01(0.8f, 0.2f, 0.1f), Is.EqualTo(1f).Within(0.0001f));
        }
    }
}
