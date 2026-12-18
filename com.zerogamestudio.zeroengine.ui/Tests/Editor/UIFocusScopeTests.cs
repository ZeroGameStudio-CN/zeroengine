using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests
{
    public sealed class UIFocusScopeTests
    {
        private RectTransform root;
        private UIFocusScope scope;
        private EventSystem events;

        private static RectTransform Rect(string name, Transform parent, float x = 0, float y = 0, float width = 60, float height = 28)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, y);
            return rect;
        }

        private static Button Row(Transform parent, float y, float x = 0, float width = 60) =>
            Rect("row", parent, x, y, width).gameObject.AddComponent<Button>();

        [SetUp]
        public void SetUp()
        {
            root = Rect("host", null);
            events = new GameObject("player events").AddComponent<EventSystem>();
            scope = UIFocusScope.For(root);
            scope.Configure(events, true);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(root.gameObject);
            Object.DestroyImmediate(events.gameObject);
        }

        [Test]
        public void ParentCannotEnterChildOrClearItsSelection()
        {
            var first = Row(root, 60);
            var child = UIFocusScope.For(Rect("child", root));
            child.Configure(events);
            var popup = Row(child.transform, 20);
            var last = Row(root, -40);
            Assert.That(scope.Select(first), Is.True);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(last.gameObject));
            scope.Suspend();
            Assert.That(child.Select(popup), Is.True);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.False);
            scope.ClearSelection();
            Assert.That(events.currentSelectedGameObject, Is.SameAs(popup.gameObject));
            child.Suspend();
            scope.Resume();
            scope.Restore();
            Assert.That(events.currentSelectedGameObject, Is.SameAs(last.gameObject));
        }

        [Test]
        public void InvalidTargetUsesDefaultThenFirstAndEmptyScopeKeepsNoDeadSelection()
        {
            var first = Row(root, 80);
            var original = Row(root, 20);
            var fallback = Row(root, -40);
            scope.DefaultSelection = fallback;
            scope.Select(original);
            int before = scope.Revision;
            scope.Suspend();
            original.interactable = false;
            scope.Resume();
            Assert.That(scope.Restore(before), Is.False);
            Assert.That(scope.Restore(), Is.True);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(fallback.gameObject));
            fallback.gameObject.SetActive(false);
            Assert.That(scope.Restore(), Is.True);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(first.gameObject));
            first.interactable = false;
            Assert.That(scope.Restore(), Is.False);
            Assert.That(events.currentSelectedGameObject, Is.Null);
        }

        [Test]
        public void NavigationNoneRequiresAnExplicitHostOptInForSourceAndDestination()
        {
            var first = Row(root, 80);
            var skip = Row(root, 50);
            var last = Row(root, 20);
            first.navigation = skip.navigation = last.navigation = new Navigation { mode = Navigation.Mode.None };
            events.SetSelectedGameObject(first.gameObject);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.False);
            scope.Include = candidate => candidate == first || candidate == last;
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(last.gameObject));
            last.navigation = new Navigation { mode = Navigation.Mode.Explicit };
            Assert.That(scope.TryMove(MoveDirection.Up), Is.False);
        }

        [Test]
        public void NarrowIconEntersOverlappingWideRowButExplicitLinksStayNative()
        {
            var first = Row(root, 75, -150, 24);
            var wide = Row(root, 20, 0, 360);
            scope.Select(first);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(wide.gameObject));
            wide.navigation = new Navigation { mode = Navigation.Mode.Explicit };
            Assert.That(scope.TryMove(MoveDirection.Up), Is.False);
        }

        [TestCase(9, 13, 5, MoveDirection.Down, 12)]
        [TestCase(12, 13, 5, MoveDirection.Up, 7)]
        [TestCase(12, 13, 5, MoveDirection.Down, -1)]
        [TestCase(4, 13, 5, MoveDirection.Right, -1)]
        [TestCase(5, 13, 5, MoveDirection.Left, -1)]
        [TestCase(-1, 13, 5, MoveDirection.Left, -1)]
        [TestCase(1, 13, 0, MoveDirection.Up, -1)]
        public void NeighborUsesDataBoundaries(int index, int count, int columns, MoveDirection direction, int expected)
        {
            Assert.That(VirtualFocusGrid.Neighbor(index, count, columns, direction), Is.EqualTo(expected));
        }

        [Test]
        public void LateMaterializationUsesLatestKeyAndDoesNotStealAfterDismissal()
        {
            var grid = root.gameObject.AddComponent<DeferredGridForTests>();
            grid.First = Row(root, 90);
            grid.Recycled = Row(root, 30);
            scope.Select(grid.First);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(grid.Requested, Is.EqualTo(2));
            grid.Bound = 1;
            scope.RefreshSelection();
            Assert.That(events.currentSelectedGameObject, Is.SameAs(grid.First.gameObject));
            grid.Bound = 2;
            scope.RefreshSelection();
            Assert.That(events.currentSelectedGameObject, Is.SameAs(grid.Recycled.gameObject));
            scope.Suspend();
            grid.Keys.Reverse();
            grid.Bound = -1;
            scope.Resume();
            scope.Restore();
            Assert.That(grid.Requested, Is.EqualTo(1), "same key at its new index");
            scope.Suspend();
            events.SetSelectedGameObject(null);
            grid.Bound = 1;
            scope.RefreshSelection();
            Assert.That(events.currentSelectedGameObject, Is.Null);
        }

        [Test]
        public void HoldingCaptureNeverReopensSuspendedPanelOrConsumesNativeControls()
        {
            var first = Row(root, 10);
            var bar = Rect("bar", root).gameObject.AddComponent<Scrollbar>();
            scope.Select(first);
            var outer = scope.HoldNavigation();
            using (scope.HoldNavigation())
            {
                outer.Dispose();
                Assert.That(scope.Active, Is.False);
                scope.Suspend();
            }
            Assert.That(scope.Active, Is.False);
            scope.Resume();
            Assert.That(scope.Active, Is.True);
            events.SetSelectedGameObject(bar.gameObject);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.False);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(bar.gameObject));
        }

        [Test]
        public void SynchronousListRefreshAndNestedVisibilityDoNotDoubleDispatch()
        {
            var grid = root.gameObject.AddComponent<DeferredGridForTests>();
            grid.First = Row(root, 80);
            grid.Recycled = Row(root, 0);
            grid.Bound = 1;
            grid.BoundCallback = scope.RefreshSelection;
            scope.Select(grid.First);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(grid.Recycled.gameObject));
            Assert.That(scope.WaitingForItem, Is.False);
            var visible = new List<bool>();
            scope.NavigationVisibilityChanged += visible.Add;
            using (scope.HoldNavigation())
            {
                scope.Suspend();
                scope.Resume();
            }
            scope.UsePointer();
            scope.UsePointer();
            scope.UsePointer(false);
            Assert.That(visible, Is.EqualTo(new[] { false, true, false, true }));
        }

        [Test]
        public void RepeatedMovementAtEndPreservesOutstandingRequestAndKeyAcrossReuse()
        {
            var grid = root.gameObject.AddComponent<DeferredGridForTests>();
            grid.First = Row(root, 80);
            grid.Recycled = Row(root, 0);
            scope.Select(grid.First);
            for (int i = 0; i < 5; ++i) Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(grid.Requested, Is.EqualTo(3));
            grid.Bound = 3;
            scope.RefreshSelection();
            grid.Bound = 2;
            scope.Suspend();
            scope.Resume();
            scope.Restore();
            Assert.That(grid.Requested, Is.EqualTo(3));
            grid.Keys.RemoveAt(3);
            scope.RefreshSelection();
            scope.RefreshSelection();
            Assert.That(grid.Requested, Is.EqualTo(2));
            Assert.That(scope.WaitingForItem, Is.False);
        }

        [Test]
        public void ReadOnlyPanelScrollRespectsScopeAndRejectsAmbiguousTargets()
        {
            ScrollRect AddList(Transform parent)
            {
                var v = Rect("panel", parent, 0, 0, 160, 100).gameObject.AddComponent<ScrollRect>();
                v.viewport = (RectTransform)v.transform;
                v.content = Rect("content", v.transform, 0, -100, 160, 300);
                return v;
            }

            var view = AddList(root);
            var modal = UIFocusScope.For(Rect("popup", root));
            var child = AddList(modal.transform);
            var before = child.content.anchoredPosition;
            Assert.That(scope.TryScroll(Vector2.down * 40), Is.True);
            Assert.That(view.content.anchoredPosition.y, Is.EqualTo(-60f).Within(.01f));
            Assert.That(child.content.anchoredPosition, Is.EqualTo(before));
            AddList(root);
            Assert.That(scope.TryScroll(Vector2.down * 40), Is.False);
            scope.Suspend();
            Assert.That(scope.TryScroll(Vector2.down * 40), Is.False);
        }

        [Test]
        public void ManualScrollAndScrollbarYieldAndTheNextMoveReentersVisibleRows()
        {
            var view = Rect("viewport", root, 0, 0, 180, 120).gameObject.AddComponent<ScrollRect>();
            view.viewport = (RectTransform)view.transform;
            view.horizontal = false;
            view.content = Rect("content", view.transform, 0, -180, 180, 480);
            var first = Row(view.content, 220);
            var last = Row(view.content, -220);
            var bar = Rect("bar", view.transform).gameObject.AddComponent<Scrollbar>();
            view.verticalScrollbar = bar;
            scope.Select(first, true);
            var follow = view.GetComponent<ScrollFocus>();
            Assert.That(follow, Is.Not.Null);
            bar.GetComponent<ScrollFocusHandle>().OnPointerDown(new PointerEventData(events));
            Assert.That(follow.Target, Is.Null);
            scope.Select(first);
            Assert.That(ScrollFocus.ScrollBy(view, Vector2.down * 800), Is.True);
            Assert.That(follow.Target, Is.Null);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(first.gameObject));
            scope.TryMove(MoveDirection.Down);
            Assert.That(events.currentSelectedGameObject, Is.SameAs(last.gameObject));
        }

        [Test]
        public void TryScrollFiltersHiddenCanvasGroupsRecognizesScrollbarAndCustomResolvers()
        {
            ScrollRect AddVerticalList(Transform parent, string name, float contentHeight = 300f)
            {
                var v = Rect(name, parent, 0, 0, 160, 100).gameObject.AddComponent<ScrollRect>();
                v.viewport = (RectTransform)v.transform;
                v.horizontal = false;
                v.vertical = true;
                v.content = Rect("content", v.transform, 0, -100, 160, contentHeight);
                return v;
            }

            var visibleList = AddVerticalList(root, "visible");
            var hiddenList = AddVerticalList(root, "hidden");
            var hiddenGroup = hiddenList.gameObject.AddComponent<CanvasGroup>();
            hiddenGroup.alpha = 0f;

            // Hidden tab CanvasGroup(alpha=0) must not create ambiguity.
            Assert.That(scope.TryScroll(Vector2.down * 40), Is.True);
            Assert.That(visibleList.content.anchoredPosition.y, Is.EqualTo(-60f).Within(.01f));
            Assert.That(hiddenList.content.anchoredPosition.y, Is.EqualTo(-100f).Within(.01f));

            // Selecting a Scrollbar belonging to a visible ScrollRect routes directly to it.
            hiddenGroup.alpha = 1f;
            var bar = Rect("bar", root).gameObject.AddComponent<Scrollbar>();
            hiddenList.verticalScrollbar = bar;
            events.SetSelectedGameObject(bar.gameObject);
            Assert.That(scope.TryScroll(Vector2.down * 30), Is.True);
            Assert.That(hiddenList.content.anchoredPosition.y, Is.EqualTo(-70f).Within(.01f));

            // ScrollTargetResolver overrides panel scan (e.g. floating description tooltip).
            var externalRoot = Rect("externalTooltip", null, 0, 0, 160, 100);
            try
            {
                var externalScroll = AddVerticalList(externalRoot, "tooltipScroll");
                scope.ScrollTargetResolver = _ => externalScroll;
                Assert.That(scope.TryScrollAxis(-25f), Is.True);
                Assert.That(externalScroll.content.anchoredPosition.y, Is.EqualTo(-75f).Within(.01f));
            }
            finally
            {
                scope.ScrollTargetResolver = null;
                Object.DestroyImmediate(externalRoot.gameObject);
            }

            // TryScrollAxis adapts to a horizontal-only list.
            visibleList.gameObject.SetActive(false);
            hiddenList.gameObject.SetActive(false);
            events.SetSelectedGameObject(null);
            var horizontalList = Rect("horiz", root, 0, 0, 100, 100).gameObject.AddComponent<ScrollRect>();
            horizontalList.viewport = (RectTransform)horizontalList.transform;
            horizontalList.horizontal = true;
            horizontalList.vertical = false;
            horizontalList.content = Rect("content", horizontalList.transform, 100, 0, 300, 100);
            float beforeX = horizontalList.horizontalNormalizedPosition;
            Assert.That(scope.TryScrollAxis(40f), Is.True);
            Assert.That(horizontalList.horizontalNormalizedPosition, Is.GreaterThan(beforeX));
        }

        [Test]
        public void BareScrollRectAutoAttachesScrollFocusAndGlobalPointerModePropagates()
        {
            var view = Rect("bareScroll", root, 0, 0, 180, 120).gameObject.AddComponent<ScrollRect>();
            view.viewport = (RectTransform)view.transform;
            view.horizontal = false;
            view.content = Rect("content", view.transform, 0, -180, 180, 480);
            var bar = Rect("bar", view.transform).gameObject.AddComponent<Scrollbar>();
            view.verticalScrollbar = bar;

            scope.EnsureScrollFocusAttached();
            Assert.That(view.GetComponent<ScrollFocus>(), Is.Not.Null);
            Assert.That(bar.GetComponent<ScrollFocusHandle>(), Is.Not.Null);

            UIFocusScope.SetPointerMode(events, true);
            Assert.That(UIFocusScope.GetPointerMode(events), Is.True);
            Assert.That(scope.NavigationVisible, Is.False);

            UIFocusScope.SetPointerMode(events, false);
            Assert.That(UIFocusScope.GetPointerMode(events), Is.False);
            Assert.That(scope.NavigationVisible, Is.True);
        }

        [Test]
        public void UITextInputGuardIsolatesNavigationAndRestoresOnBlur()
        {
            var field = Rect("input", root).gameObject.AddComponent<InputField>();
            events.sendNavigationEvents = true;
            events.SetSelectedGameObject(field.gameObject);
            Assert.That(UITextInputGuard.IsEditingTextInput(events), Is.True);

            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.False);

            field.readOnly = true;
            Assert.That(UITextInputGuard.IsEditingTextInput(events), Is.False);
            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.True);

            field.readOnly = false;
            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.False);

            // In gamepad mode, highlighting an unfocused field must keep directional navigation enabled.
            UITextInputGuard.SetRequireFocusForNavigation(events, true);
            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.True);
            UITextInputGuard.SetRequireFocusForNavigation(events, false);
            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.False);

            events.SetSelectedGameObject(null);
            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.True);
        }

        [Test]
        public void VirtualListPendingIndexAndNotifyChangedReconcileImmediately()
        {
            var grid = root.gameObject.AddComponent<DeferredGridForTests>();
            grid.First = Row(root, 80);
            grid.Recycled = Row(root, 0);
            scope.Select(grid.First);
            Assert.That(scope.TryMove(MoveDirection.Down), Is.True);
            Assert.That(scope.IsVirtualIndexPending(grid, 1), Is.True);
            Assert.That(scope.GetPendingVirtualIndex(grid), Is.EqualTo(1));

            grid.Bound = 1;
            scope.NotifyVirtualListChanged(grid);
            Assert.That(scope.WaitingForItem, Is.False);
            Assert.That(scope.GetPendingVirtualIndex(grid), Is.EqualTo(-1));
            Assert.That(events.currentSelectedGameObject, Is.SameAs(grid.Recycled.gameObject));
        }

        [Test]
        public void NewlyOpenedScopeInheritsPointerModeAndSnapshotBroadcastPreventsReentrancyCrash()
        {
            UIFocusScope.SetPointerMode(events, true);
            var latePanel = Rect("latePanel", null, 0, 0, 200, 200);
            var siblingPanel = Rect("siblingPanel", null, 0, 0, 200, 200);
            try
            {
                var lateScope = UIFocusScope.For(latePanel);
                lateScope.Configure(events);
                Assert.That(lateScope.NavigationVisible, Is.False);

                var siblingScope = UIFocusScope.For(siblingPanel);
                siblingScope.Configure(events);
                lateScope.NavigationVisibilityChanged += _ => siblingPanel.gameObject.SetActive(false);

                Assert.DoesNotThrow(() => UIFocusScope.SetPointerMode(events, false));
                Assert.That(lateScope.NavigationVisible, Is.True);
            }
            finally
            {
                UIFocusScope.SetPointerMode(events, false);
                Object.DestroyImmediate(latePanel.gameObject);
                Object.DestroyImmediate(siblingPanel.gameObject);
            }
        }

        [Test]
        public void OverlappingTextInputGuardAndCoreNavigationLockPreserveLockUntilBothRelease()
        {
            var field = Rect("input", root).gameObject.AddComponent<InputField>();
            events.sendNavigationEvents = true;
            events.SetSelectedGameObject(field.gameObject);
            scope.RefreshSelection();
            Assert.That(events.sendNavigationEvents, Is.False);

            using (var externalLock = ZeroEngine.Core.UINavigationEventLock.Acquire(events))
            {
                events.SetSelectedGameObject(null);
                scope.RefreshSelection();
                // Rebind / external lock still held, so text blur must NOT re-enable navigation early.
                Assert.That(events.sendNavigationEvents, Is.False);
            }

            Assert.That(events.sendNavigationEvents, Is.True);
        }

        [Test]
        public void SuspendingScopeSynchronizesTextInputGuardRelease()
        {
            var field = Rect("input", root).gameObject.AddComponent<InputField>();
            var siblingRoot = Rect("pausedSibling", null);
            try
            {
                var siblingScope = UIFocusScope.For(siblingRoot);
                siblingScope.Configure(events);
                siblingScope.Suspend();

                events.sendNavigationEvents = true;
                events.SetSelectedGameObject(field.gameObject);
                scope.RefreshSelection();
                Assert.That(events.sendNavigationEvents, Is.False);

                // Even if BasePanel calls Suspend() BEFORE ClearSelection() while a paused sibling exists,
                // suspending the last active scope must release UITextInputGuard immediately.
                scope.Suspend();
                Assert.That(events.sendNavigationEvents, Is.True,
                    "Suspending the last active scope must release UITextInputGuard even when a paused sibling exists.");

                // When an active sibling scope remains, ClearSelection() must release UITextInputGuard immediately.
                siblingScope.Resume();
                scope.Resume();
                scope.RefreshSelection();
                Assert.That(events.sendNavigationEvents, Is.False);
                scope.Suspend();
                scope.ClearSelection();
                Assert.That(events.sendNavigationEvents, Is.True,
                    "ClearSelection() after Suspend() must release UITextInputGuard synchronously.");

                // Switching to gamepad mode while holding a lock on an unfocused input field releases immediately.
                events.SetSelectedGameObject(field.gameObject);
                siblingScope.RefreshSelection();
                Assert.That(events.sendNavigationEvents, Is.False);
                UITextInputGuard.SetRequireFocusForNavigation(events, true);
                Assert.That(UITextInputGuard.GetRequireFocusForNavigation(events), Is.True);
                Assert.That(events.sendNavigationEvents, Is.True,
                    "Enabling RequireFocusForNavigation must immediately release an unfocused input lock.");
            }
            finally
            {
                UITextInputGuard.SetRequireFocusForNavigation(events, false);
                UITextInputGuard.Release(events);
                Object.DestroyImmediate(siblingRoot.gameObject);
            }
        }
    }

    public sealed class DeferredGridForTests : MonoBehaviour, IVirtualFocusList
    {
        public readonly List<string> Keys = new() { "A", "B", "C", "D" };
        public int Count => Keys.Count;
        public int Columns => 1;
        public int Requested = -1, Bound = -1;
        public Button First, Recycled;
        public bool IsFocusable(int index) => index >= 0 && index < Count;
        public string KeyAt(int index) => Keys[index];
        public int IndexOfKey(string key) => Keys.IndexOf(key);
        public int IndexOf(Selectable item) => item == First ? 0 : item == Recycled ? Bound : -1;
        public System.Action BoundCallback;
        public bool RequestItem(int index) { Requested = index; BoundCallback?.Invoke(); return true; }
        public Selectable GetItem(int index) => index == 0 ? First : index == Bound ? Recycled : null;
    }
}
