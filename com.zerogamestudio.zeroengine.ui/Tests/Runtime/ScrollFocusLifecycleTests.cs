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

        [UnityTest]
        public IEnumerator AutoFollowSurvivesPointerPauseAndAsyncRowReplacement()
        {
            var root = Rect("scope", null, 220, 140);
            var events = new GameObject("events", typeof(EventSystem)).GetComponent<EventSystem>();
            try
            {
                var scope = UIFocusScope.For(root);
                scope.Configure(events);
                Assert.That(scope.Restore(), Is.False);
                yield return null;
                var scroll = root.gameObject.AddComponent<ScrollRect>();
                scroll.viewport = root;
                scroll.content = Rect("content", root, 220, 520);
                var first = Rect("first", scroll.content, 120, 25).gameObject.AddComponent<Button>();
                var next = Rect("next", scroll.content, 120, 25).gameObject.AddComponent<Button>();
                yield return null;
                Assert.That(events.currentSelectedGameObject, Is.SameAs(first.gameObject));
                Assert.That(root.GetComponent<ScrollFocus>().Target, Is.SameAs(first.transform));
                scope.UsePointer();
                Assert.That(root.GetComponent<ScrollFocus>().Target, Is.Null);
                events.SetSelectedGameObject(null);
                yield return null;
                Assert.That(events.currentSelectedGameObject, Is.Null);
                scope.UsePointer(false);
                scope.Restore();
                first.interactable = false;
                yield return null;
                Assert.That(events.currentSelectedGameObject, Is.SameAs(next.gameObject));
                scope.Suspend();
                events.SetSelectedGameObject(null);
                yield return null;
                Assert.That(events.currentSelectedGameObject, Is.Null);
                scope.Resume();
                Assert.That(scope.Restore(), Is.True);
                Assert.That(events.currentSelectedGameObject, Is.SameAs(next.gameObject));
            }
            finally
            {
                Object.Destroy(root.gameObject);
                Object.Destroy(events.gameObject);
            }
            yield return null;
        }

        [UnityTest]
        public IEnumerator FocusScopeLateUpdateRunsAfterInputFieldActivation()
        {
            var events = new GameObject("Events", typeof(EventSystem)).GetComponent<EventSystem>();
            var scopeRoot = Rect("ScopeBeforeInput", null, 300f, 120f);
            var scope = UIFocusScope.For(scopeRoot);
            scope.Configure(events);

            // Create InputField AFTER UIFocusScope so order-0 LateUpdate would otherwise run UIFocusScope first.
            var canvasGo = new GameObject("InputCanvas", typeof(RectTransform), typeof(Canvas));
            var inputRect = Rect("LateCreatedInput", canvasGo.transform, 200f, 40f);
            var textRect = Rect("Text", inputRect, 200f, 40f);
            var text = textRect.gameObject.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var field = inputRect.gameObject.AddComponent<InputField>();
            field.textComponent = text;
            try
            {
                events.sendNavigationEvents = true;
                UITextInputGuard.SetRequireFocusForNavigation(events, true);
                events.SetSelectedGameObject(field.gameObject);
                field.ActivateInputField();

                // Single frame: InputField.LateUpdate activates isFocused and UIFocusScope.LateUpdate (order 100)
                // must isolate navigation in that same LateUpdate pass before the next frame's Update runs.
                yield return null;
                Assert.That(field.isFocused, Is.True);
                Assert.That(events.sendNavigationEvents, Is.False);
            }
            finally
            {
                UITextInputGuard.SetRequireFocusForNavigation(events, false);
                UITextInputGuard.Release(events);
                Object.Destroy(canvasGo);
                Object.Destroy(scopeRoot.gameObject);
                Object.Destroy(events.gameObject);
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
