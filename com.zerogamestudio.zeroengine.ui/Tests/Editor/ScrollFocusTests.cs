using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests
{
    public sealed class ScrollFocusTests
    {
        private ScrollRect view;
        private ScrollFocus follow;

        [SetUp]
        public void SetUp()
        {
            view = List(null);
            follow = view.gameObject.AddComponent<ScrollFocus>();
            follow.Padding = new Vector2(50, 50);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(view.gameObject);

        [TestCase(false)]
        [TestCase(true)]
        public void RevealsBeforeClippingAndRespectsTheOtherAxis(bool horizontal)
        {
            view.horizontal = horizontal;
            view.vertical = !horizontal;
            var item = Row(view, new Vector2(320, -320));
            follow.Reveal(item, true);
            Assert.That(view.content.anchoredPosition, Is.EqualTo(horizontal ? new Vector2(-30, 0) : new Vector2(0, 30)));
            follow.Reveal(item, true);
            Assert.That(view.content.anchoredPosition, Is.EqualTo(horizontal ? new Vector2(-30, 0) : new Vector2(0, 30)));
        }

        [Test]
        public void HandlesOffsetsScalingAndCounterRotatedRows()
        {
            var viewport = view.viewport;
            viewport.localRotation = Quaternion.Euler(0, 0, -15);
            view.content.pivot = new Vector2(.5f, .5f);
            view.content.anchoredPosition = new Vector2(500, -500);
            var item = Row(view, new Vector2(10, -300));
            item.localRotation = Quaternion.Euler(0, 0, 15);
            item.localScale = Vector3.one * 1.1f;
            follow.Reveal(item, true);
            var corners = new Vector3[4];
            item.GetWorldCorners(corners);
            float bottom = float.MaxValue;
            foreach (var c in corners) bottom = Mathf.Min(bottom, viewport.InverseTransformPoint(c).y);
            Assert.That(bottom, Is.EqualTo(-350f).Within(.05f));
            Assert.That(view.content.anchoredPosition.x, Is.EqualTo(500f));
        }

        [Test]
        public void OversizedPaddingAndItemAreStableAndContentCannotOverscroll()
        {
            follow.Padding = Vector2.one * 500f;
            var row = Row(view, new Vector2(0, -940));
            follow.Reveal(row, true);
            Assert.That(view.content.anchoredPosition.y, Is.EqualTo(600f));
            row.anchoredPosition = Vector2.zero;
            follow.Reveal(row, true);
            Assert.That(view.content.anchoredPosition.y, Is.Zero);
            row.anchoredPosition = new Vector2(0, -200);
            row.sizeDelta = new Vector2(60, 500);
            for (int i = 0; i < 3; i++) follow.Reveal(row, true);
            Assert.That(view.content.anchoredPosition.y, Is.EqualTo(250f));
        }

        [Test]
        public void NestedRevealHonorsScopeAndManualInputReleasesEachView()
        {
            var inner = List(view.content);
            inner.viewport.anchoredPosition = new Vector2(0, -500);
            var item = Row(inner, new Vector2(0, -660));
            var button = item.gameObject.AddComponent<Button>();
            ScrollFocus.RevealSelection(button, inner.transform, true);
            var nested = inner.GetComponent<ScrollFocus>();
            Assert.That(nested.Target, Is.SameAs(item));
            Assert.That(follow.Target, Is.Null);
            ScrollFocus.RevealSelection(button, view.transform, true);
            Assert.That(follow.Target, Is.SameAs(item));
            Assert.That(view.content.anchoredPosition.y, Is.GreaterThan(0f));
            nested.OnBeginDrag(null);
            follow.OnScroll(null);
            Assert.That(nested.Target, Is.Null);
            Assert.That(follow.Target, Is.Null);
        }

        [Test]
        public void DirectionalMoveFollowsOnlyAfterSuccessfulSelection()
        {
            var original = EventSystem.current;
            var events = new GameObject("Test events", typeof(EventSystem)).GetComponent<EventSystem>();
            try
            {
                if (EventSystem.current != events)
                    typeof(EventSystem).GetMethod("OnEnable", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(events, null);
                EventSystem.current = events;
                var first = Row(view, Vector2.zero).gameObject.AddComponent<Button>();
                var last = Row(view, new Vector2(0, -630)).gameObject.AddComponent<Button>();
                var nav = new DirectionalFocusNavigation(view.transform);
                events.SetSelectedGameObject(first.gameObject);
                Assert.That(nav.TryMove(last, MoveDirection.Down), Is.False);
                Assert.That(follow.Target, Is.Null);
                Assert.That(nav.TryMove(first, MoveDirection.Down), Is.True);
                Assert.That(events.currentSelectedGameObject, Is.SameAs(last.gameObject));
                Assert.That(follow.Target, Is.SameAs(last.transform));
                follow.Cancel();
                Assert.That(follow.Target, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(events.gameObject);
                if (original) EventSystem.current = original;
            }
        }

        private static ScrollRect List(Transform parent)
        {
            var rect = Rect("List", parent, 400);
            var scroll = rect.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = rect;
            scroll.content = Rect("Content", rect, 1000);
            scroll.horizontal = false;
            scroll.vertical = true;
            return scroll;
        }

        private static RectTransform Row(ScrollRect owner, Vector2 position)
        {
            var item = Rect("Row", owner.content, 60);
            item.anchoredPosition = position;
            return item;
        }

        private static RectTransform Rect(string name, Transform parent, float size)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.up;
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = Vector2.one * size;
            return rect;
        }
    }
}
