using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Tutorial.Guidance;

namespace ZeroEngine.Tutorial.Tests
{
    public sealed class TutorialOverlayAvoidanceTests
    {
        [Test]
        public void IndependentLeasesRestoreTheAuthoredPositionWithoutFollowingTheCardsOwnControls()
        {
            var root = new GameObject("Coaching layout test", typeof(RectTransform), typeof(Canvas));
            try
            {
                root.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                RectTransform Child(Transform parent, string name)
                {
                    var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
                    rect.SetParent(parent, false);
                    rect.sizeDelta = new Vector2(60, 30);
                    return rect;
                }
                var card = Child(root.transform, "card");
                var target = Child(root.transform, "external button");
                var internalButton = Child(card, "card button");
                Canvas.ForceUpdateCanvases();
                var home = card.anchoredPosition;
                var placement = new TutorialOverlayAvoidance();
                var live = new List<RectTransform> { internalButton };
                using (var first = placement.RegisterTargets(live))
                {
                    Assert.That(placement.GetPosition(card, home), Is.EqualTo(home));
                    live.Add(target);
                    var clear = placement.GetPosition(card, home);
                    Assert.That(clear, Is.Not.EqualTo(home));
                    card.anchoredPosition = clear;
                    using (placement.RegisterTargets(new[] { target }))
                    {
                        first.Dispose();
                        Assert.That(placement.GetPosition(card, home), Is.EqualTo(clear));
                    }
                    Assert.That(placement.GetPosition(card, home), Is.EqualTo(home));
                }
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void ClearsAllButtonsWithoutChangingColumnsRegardlessOfRegistrationOrder()
        {
            var panel = new Rect(400, 260, 180, 120);
            var bounds = new Rect(0, 0, 600, 400);
            var top = new Rect(500, 345, 70, 40);
            var lower = new Rect(450, 225, 130, 35);
            foreach (var targets in new[] { new[] { top, lower }, new[] { lower, top } })
            {
                Assert.That(TutorialOverlayAvoidance.TryGetScreenOffset(panel, bounds, targets, 10, out var offset), Is.True);
                Assert.That(offset, Is.EqualTo(new Vector2(0, -165)));
            }
        }

        [Test]
        public void FullHeightTargetUsesTheNearestFreeColumnInsideTheSafeArea()
        {
            var panel = new Rect(430, 250, 140, 120);
            var target = new Rect(420, 30, 100, 350);
            Assert.That(TutorialOverlayAvoidance.TryGetScreenOffset(panel, new Rect(20, 30, 560, 350),
                new[] { target }, 10, out var offset), Is.True);
            Assert.That(offset, Is.EqualTo(new Vector2(-160, 0)));
        }

        [Test]
        public void DistinguishesClearanceTightFitAndNoFit()
        {
            var panel = new Rect(120, 0, 100, 100);
            var bounds = new Rect(0, 0, 220, 100);
            Assert.That(TutorialOverlayAvoidance.TryGetScreenOffset(panel, bounds, new[] { new Rect(20, 0, 100, 100) },
                16, out var offset), Is.True);
            Assert.That(offset, Is.EqualTo(Vector2.zero), "Touching already leaves the button unobstructed.");
            Assert.That(TutorialOverlayAvoidance.TryGetScreenOffset(panel, bounds, new[] { new Rect(100, 0, 120, 100) },
                16, out offset), Is.True);
            Assert.That(offset, Is.EqualTo(new Vector2(-120, 0)), "Keep the control visible when only a zero-padding fit exists.");
            Assert.That(TutorialOverlayAvoidance.TryGetScreenOffset(panel, bounds, new[] { bounds }, 16, out offset), Is.False);
            Assert.That(offset, Is.EqualTo(Vector2.zero));
        }
    }
}
