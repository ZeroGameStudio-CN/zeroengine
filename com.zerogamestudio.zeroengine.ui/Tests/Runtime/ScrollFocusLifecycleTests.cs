using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests
{
    public sealed class ScrollFocusLifecycleTests
    {
        [UnityTest]
        public IEnumerator TiltedListRevealsRapidSelectionAtPauseAndYieldsToManualScroll()
        {
            var canvas = new GameObject("Canvas", typeof(Canvas)).GetComponent<Canvas>();
            var oldScale = Time.timeScale;
            try
            {
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                float h = Screen.height;
                Assert.That(h, Is.GreaterThan(0f));
                var viewport = Rect("Tilted viewport", canvas.transform, h * .36f, h * 1.4f);
                viewport.localRotation = Quaternion.Euler(0f, 0f, -15f);
                var scroll = viewport.gameObject.AddComponent<ScrollRect>();
                scroll.viewport = viewport;
                scroll.horizontal = false;
                scroll.movementType = ScrollRect.MovementType.Clamped;
                scroll.content = Rect("Content", viewport, viewport.rect.width, h * 3);
                scroll.content.anchorMin = scroll.content.anchorMax = scroll.content.pivot = new Vector2(.5f, 1);
                scroll.content.anchoredPosition = Vector2.zero;
                var first = Row(scroll.content, h, .9f);
                var last = Row(scroll.content, h, 1.65f);
                var follow = scroll.gameObject.AddComponent<ScrollFocus>();
                follow.Padding = Vector2.up * (.37f * h);
                follow.Duration = .1f;
                Canvas.ForceUpdateCanvases();
                Time.timeScale = 0f;
                follow.Reveal(first);
                yield return null;
                follow.Reveal(last);
                yield return new WaitForSecondsRealtime(.22f);
                var corners = new Vector3[4];
                last.GetWorldCorners(corners);
                float bottom = float.MaxValue;
                foreach (var c in corners) bottom = Mathf.Min(bottom, viewport.InverseTransformPoint(c).y);
                Assert.That(bottom - viewport.rect.yMin, Is.EqualTo(follow.Padding.y).Within(.5f));
                AssertVisible(last);

                var drag = new PointerEventData(EventSystem.current);
                ExecuteEvents.Execute(scroll.gameObject, drag, ExecuteEvents.beginDragHandler);
                scroll.content.anchoredPosition = Vector2.up * (.2f * h);
                ExecuteEvents.Execute(scroll.gameObject, drag, ExecuteEvents.endDragHandler);
                yield return new WaitForSecondsRealtime(.18f);
                Assert.That(scroll.content.anchoredPosition.y, Is.EqualTo(.2f * h).Within(.5f));
                Assert.That(follow.Target, Is.Null);
                // Zero padding still respects the physical display even if the mask extends off screen.
                follow.Padding = Vector2.zero;
                follow.Reveal(last, true);
                AssertVisible(last);
                follow.OnScroll(null);
                Assert.That(follow.Target, Is.Null);
                follow.Reveal(first);
                scroll.gameObject.SetActive(false);
                Assert.That(follow.Target, Is.Null);
            }
            finally
            {
                Time.timeScale = oldScale;
                Object.Destroy(canvas.gameObject);
            }
            yield return null;
        }

        private static void AssertVisible(RectTransform row)
        {
            var corners = new Vector3[4];
            row.GetWorldCorners(corners);
            foreach (var c in corners)
            {
                Vector2 pixel = RectTransformUtility.WorldToScreenPoint(null, c);
                Assert.That(pixel.y, Is.InRange(-1f, Screen.height + 1f));
            }
        }

        private static RectTransform Row(RectTransform parent, float height, float offset)
        {
            var row = Rect("Row", parent, height * .25f, height * .065f);
            row.anchorMin = row.anchorMax = new Vector2(.5f, 1);
            row.anchoredPosition = Vector2.down * (height * offset);
            row.localRotation = Quaternion.Euler(0f, 0f, 15f);
            return row;
        }

        private static RectTransform Rect(string name, Transform parent, float width, float height)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(width, height);
            return rect;
        }
    }
}
