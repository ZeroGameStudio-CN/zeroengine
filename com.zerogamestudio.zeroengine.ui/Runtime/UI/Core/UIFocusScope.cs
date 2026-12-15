using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI
{
    /// <summary>
    /// One per independently navigable panel. The host owns its stack, player and input maps.
    /// A host using native uGUI movement only needs to forward manual scrolling and mode changes.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class UIFocusScope : MonoBehaviour
    {
        [SerializeField] private EventSystem eventSystem;
        [SerializeField] private bool wrapAround;
        private DirectionalFocusNavigation navigation;
        private readonly Dictionary<IVirtualFocusList, Bookmark> remembered = new();
        private Bookmark saved;
        private Bookmark pending;
        private GameObject pendingOrigin;
        private GameObject observed;
        private bool paused, pointer, ownsSelection, restoring, issuingRequest, visible;
        private int revision, holds;
        private int retries;
        private float deadline;

        public EventSystem Events => eventSystem ? eventSystem : EventSystem.current;
        public bool NavigationHeld => holds > 0;
        public bool Active => isActiveAndEnabled && !paused && holds == 0;
        public bool NavigationVisible => Active && !pointer;
        public bool WaitingForItem => pending.List != null;
        public int Revision => revision;
        public Predicate<Selectable> Include { get; set; }
        public Func<Selectable, MoveDirection, Selectable> Preferred { get; set; }
        public event Action<bool> NavigationVisibilityChanged;
        public Selectable DefaultSelection { get; set; }

        public static UIFocusScope For(Transform panel)
        {
            if (!panel) throw new ArgumentNullException(nameof(panel));
            return panel.TryGetComponent<UIFocusScope>(out var scope)
                ? scope : panel.gameObject.AddComponent<UIFocusScope>();
        }

        public void Configure(EventSystem playerEvents, bool wrap = false)
        {
            if (eventSystem != playerEvents) ClearMemory();
            eventSystem = playerEvents;
            wrapAround = wrap;
            navigation = null;
            PublishVisibility();
        }

        private DirectionalFocusNavigation Search => navigation ??=
            new DirectionalFocusNavigation(transform, wrapAround, CanEnter, true);

        private static bool Live(IVirtualFocusList list) =>
            list != null && (!(list is UnityEngine.Object obj) || obj) &&
            (!(list is Behaviour behaviour) || behaviour.isActiveAndEnabled);

        public bool Owns(Selectable item) =>
            item && item.transform.IsChildOf(transform) && item.GetComponentInParent<UIFocusScope>() == this;

        private bool SelectableHere(Selectable item) =>
            Owns(item) && item.isActiveAndEnabled && item.IsInteractable() &&
            (Include?.Invoke(item) ?? (item.navigation.mode != Navigation.Mode.None && !(item is Scrollbar)));

        private static IVirtualFocusList ListFor(Selectable item)
        {
            for (var p = item.transform; p; p = p.parent)
            {
                if (p.TryGetComponent<IVirtualFocusList>(out var list) && Live(list) && list.IndexOf(item) >= 0)
                    return list;
                if (p.GetComponent<UIFocusScope>()) break;
            }
            return null;
        }

        private Transform moveOrigin;
        private ScrollRect manualView;

        internal void ManualScroll(ScrollRect view)
        {
            if (!Active) return;
            pending = default;
            pendingOrigin = null;
            retries = 0;
            unchecked { revision++; }
            manualView = view;
        }

        // A manual scroll may leave the selected data item a screen away. Re-enter at the nearest visible row.
        private bool Reenter(Selectable from)
        {
            var view = manualView;
            manualView = null;
            if (!view || !view.content || !from.transform.IsChildOf(view.content) ||
                ScrollFocus.OverlapsViewport(view, (RectTransform)from.transform)) return false;
            using var lease = UnityEngine.Pool.ListPool<Selectable>.Get(out var rows);
            view.content.GetComponentsInChildren(false, rows);
            var origin = from.transform.position;
            float best = float.PositiveInfinity;
            Selectable nearest = null;
            foreach (var row in rows)
            {
                if (!SelectableHere(row) || row.GetComponentInParent<ScrollRect>() != view ||
                    !ScrollFocus.OverlapsViewport(view, (RectTransform)row.transform)) continue;
                float score = (origin - row.transform.position).sqrMagnitude;
                if (score < best) { best = score; nearest = row; }
            }
            return nearest && Select(nearest);
        }

        private bool CanEnter(Selectable candidate)
        {
            if (!SelectableHere(candidate)) return false;
            if (!moveOrigin) return true;
            // A list may reveal its own next row. Entering a different list must not pick a hidden buffer row.
            for (var p = candidate.transform.parent; p && p.IsChildOf(transform); p = p.parent)
            {
                if (!p.TryGetComponent<ScrollRect>(out var view) || !view.isActiveAndEnabled ||
                    !view.content || !candidate.transform.IsChildOf(view.content)) continue;
                if (moveOrigin.IsChildOf(view.content)) continue;
                if (!ScrollFocus.OverlapsViewport(view, (RectTransform)candidate.transform)) return false;
            }
            return true;
        }

        public void Remember()
        {
            var es = Events;
            if (!es || !es.currentSelectedGameObject ||
                !es.currentSelectedGameObject.TryGetComponent<Selectable>(out var item) || !Owns(item)) return;
            // A pooled object may already display another key before the panel is paused.
            if (saved.List != null && saved.Item == item && !pointer && !manualView) return;
            Save(item);
        }

        private void Save(Selectable item)
        {
            var list = ListFor(item);
            int index = list?.IndexOf(item) ?? -1;
            saved = new Bookmark(item, list, index);
            if (list != null) remembered[list] = saved;
        }

        /// <summary>Temporarily block focus while capturing input. Never resumes a paused or closed panel.</summary>
        public IDisposable HoldNavigation()
        {
            if (holds++ == 0)
            {
                Remember();
                Invalidate();
                CancelFollows();
                PublishVisibility();
            }
            return new Hold(this);
        }

        private sealed class Hold : IDisposable
        {
            private UIFocusScope scope;
            public Hold(UIFocusScope owner) => scope = owner;
            public void Dispose()
            {
                var owner = scope;
                scope = null;
                if (owner && --owner.holds == 0)
                {
                    owner.Invalidate();
                    owner.PublishVisibility();
                }
            }
        }

        public void Suspend()
        {
            if (paused) return;
            Remember();
            paused = true;
            manualView = null;
            Invalidate();
            CancelFollows();
            PublishVisibility();
        }

        public void Resume()
        {
            if (!paused) return;
            paused = false;
            Invalidate();
            PublishVisibility();
        }

        public void ClearSelection()
        {
            Invalidate();
            CancelFollows();
            var es = Events;
            if (es && !es.alreadySelecting && es.currentSelectedGameObject &&
                es.currentSelectedGameObject.TryGetComponent<Selectable>(out var item) && Owns(item))
                es.SetSelectedGameObject(null);
        }

        public void ClearMemory()
        {
            Invalidate();
            CancelFollows();
            saved = default;
            manualView = null;
            remembered.Clear();
            navigation?.ClearScrollFocus();
        }

        public void UsePointer(bool value = true)
        {
            if (pointer == value) return;
            pointer = value;
            if (pointer)
            {
                Invalidate();
                CancelFollows();
            }
            PublishVisibility();
        }

        private void OnEnable() => PublishVisibility();

        private void PublishVisibility()
        {
            if (visible == NavigationVisible) return;
            visible = NavigationVisible;
            NavigationVisibilityChanged?.Invoke(visible);
        }

        private void Invalidate()
        {
            unchecked { revision++; }
            pending = default;
            pendingOrigin = null;
            restoring = false;
            retries = 0;
            observed = null;
            ownsSelection = false;
        }

        private void CancelFollows()
        {
            using var lease = UnityEngine.Pool.ListPool<ScrollFocus>.Get(out var follows);
            GetComponentsInChildren(true, follows);
            foreach (var follow in follows)
                if (follow && follow.GetComponentInParent<UIFocusScope>(true) == this) follow.Cancel();
        }

        private void OnDisable()
        {
            Invalidate();
            manualView = null;
            CancelFollows();
            PublishVisibility();
        }

        /// <summary>Use the revision captured before an async load. A new input or panel activation supersedes it.</summary>
        public bool Restore(int expectedRevision) => expectedRevision == revision && Restore();

        public bool Restore()
        {
            if (!NavigationVisible) return false;
            Invalidate();
            return RestoreNow(true);
        }

        private bool RestoreNow(bool allowDeferred)
        {
            if (!NavigationVisible) return false;
            var es = Events;
            if (!es || es.alreadySelecting)
            {
                if (allowDeferred) retries = 3;
                return false;
            }
            if (Live(saved.List))
            {
                var index = VirtualFocusGrid.Restore(saved.List, saved.Key, saved.Index);
                if (index >= 0 && Request(saved.List, index, true)) return true;
            }
            else if (saved.List == null && SelectableHere(saved.Item))
                return Select(saved.Item, true);

            if (SelectableHere(DefaultSelection)) return Select(DefaultSelection, true);
            using var lease = UnityEngine.Pool.ListPool<Selectable>.Get(out var items);
            GetComponentsInChildren(false, items);
            foreach (var item in items)
                if (SelectableHere(item)) return Select(item, true);
            var current = es.currentSelectedGameObject;
            if (current && current.TryGetComponent<Selectable>(out var stale) && Owns(stale))
                es.SetSelectedGameObject(null);
            if (allowDeferred) retries = 3;
            return false;
        }

        public bool Select(Selectable item, bool immediate = false)
        {
            var es = Events;
            if (!Active || !SelectableHere(item)) return false;
            if (!es || es.alreadySelecting)
            {
                if (NavigationVisible)
                {
                    Invalidate();
                    Save(item);
                    retries = 3;
                }
                return false;
            }
            Invalidate();
            int stamp = revision;
            if (es.currentSelectedGameObject != item.gameObject) es.SetSelectedGameObject(item.gameObject);
            if (!Active || revision != stamp || !item || !es || es.currentSelectedGameObject != item.gameObject) return false;
            Track(item, immediate);
            return true;
        }

        private void Track(Selectable item, bool immediate)
        {
            if (!pointer) manualView = null;
            observed = item.gameObject;
            ownsSelection = true;
            Save(item);
            if (NavigationVisible) ScrollFocus.RevealSelection(item, transform, immediate, Events);
        }

        /// <summary>Route a manual scroll through the selected list, then its ancestors at a boundary.
        /// A panel with a single read-only list does not require a selected button.</summary>
        public bool TryScroll(Vector2 distance)
        {
            if (!Active || distance.sqrMagnitude < .000001f) return false;
            var es = Events;
            var current = es ? es.currentSelectedGameObject : null;
            if (current && current.activeInHierarchy)
            {
                if (current.GetComponentInParent<UIFocusScope>() != this) return false;
                bool found = false;
                for (var p = current.transform; p && p.IsChildOf(transform); p = p.parent)
                {
                    if (!p.TryGetComponent<ScrollRect>(out var scroll) || !scroll.isActiveAndEnabled ||
                        !scroll.content || !current.transform.IsChildOf(scroll.content)) continue;
                    found = true;
                    if (ScrollFocus.ScrollBy(scroll, distance)) return true;
                }
                if (found) return false;
            }
            using var lease = UnityEngine.Pool.ListPool<ScrollRect>.Get(out var views);
            GetComponentsInChildren(false, views);
            ScrollRect only = null;
            foreach (var view in views)
            {
                if (!view.isActiveAndEnabled || !view.content || view.GetComponentInParent<UIFocusScope>() != this ||
                    !(view.horizontal && distance.x != 0 || view.vertical && distance.y != 0)) continue;
                if (only) return false;
                only = view;
            }
            return only && ScrollFocus.ScrollBy(only, distance);
        }

        /// <summary>Feed this from the host's one move handler. Leave text editing, sliders and explicit links to uGUI.</summary>
        public bool HandleMove(AxisEventData data)
        {
            if (data == null || data.used || !TryMove(data.moveDir)) return false;
            data.Use();
            return true;
        }

        public bool TryMove(MoveDirection direction)
        {
            var es = Events;
            if (!Active || !es || es.alreadySelecting || direction == MoveDirection.None) return false;
            UsePointer(false);
            var current = es.currentSelectedGameObject;
            if (!current) return Restore();
            if (!current.TryGetComponent<Selectable>(out var from) || !Owns(from)) return false;
            if (from is Slider || from is Scrollbar || from is InputField || from is TMPro.TMP_InputField ||
                from.navigation.mode == Navigation.Mode.Explicit) return false;
            // Custom move handlers disable uGUI navigation and opt their own controls in explicitly.
            if (from.navigation.mode == Navigation.Mode.None && (Include == null || !Include(from))) return false;
            if (!SelectableHere(from)) return Restore();
            if (Reenter(from)) return true;
            var list = ListFor(from);
            bool waiting = list != null && pending.List == list && current == pendingOrigin;
            int start = list == null ? -1 : waiting
                ? VirtualFocusGrid.Restore(list, pending.Key, pending.Index) : list.IndexOf(from);
            var preferred = Preferred?.Invoke(from, direction);
            if (list != null && !preferred)
            {
                int index = VirtualFocusGrid.Next(list, start, direction);
                if (index >= 0)
                {
                    Invalidate();
                    return Request(list, index, false);
                }
                if (waiting) return true;
            }

            Invalidate();
            moveOrigin = from.transform;
            Selectable next;
            try { next = Search.FindNext(from, direction, preferred); }
            finally { moveOrigin = null; }
            if (!next || next == from) return false;
            var target = ListFor(next);
            if (list != null && target == list && !preferred) return false;
            Save(from);
            if (!preferred && target != null && target != list && remembered.TryGetValue(target, out var prior))
            {
                int index = VirtualFocusGrid.Restore(target, prior.Key, prior.Index);
                if (index >= 0 && Request(target, index, false)) return true;
            }
            if (!Select(next)) return false;
            if (list == null) Search.RecordMove(from, next);
            return true;
        }

        private bool Issue(IVirtualFocusList list, int index)
        {
            // A synchronous adapter may call RefreshSelection from its bind callback.
            // Complete the handoff exactly once after RequestItem has returned.
            if (issuingRequest) return false;
            issuingRequest = true;
            try { return list.RequestItem(index); }
            finally { issuingRequest = false; }
        }

        private bool Request(IVirtualFocusList list, int index, bool immediate)
        {
            int stamp = revision;
            var request = new Bookmark(null, list, index);
            var es = Events;
            var origin = es ? es.currentSelectedGameObject : null;
            if (!Issue(list, index) || revision != stamp || !NavigationVisible) return false;
            pending = request;
            pendingOrigin = origin;
            restoring = immediate;
            deadline = Time.unscaledTime + 5f;
            return ResolvePending();
        }

        private bool ResolvePending()
        {
            var list = pending.List;
            var es = Events;
            if (!Live(list) || !NavigationVisible || !es || Time.unscaledTime > deadline ||
                (es.currentSelectedGameObject && es.currentSelectedGameObject != pendingOrigin))
            {
                Invalidate();
                return false;
            }
            int current = VirtualFocusGrid.Restore(list, pending.Key, pending.Index);
            if (current < 0) { Invalidate(); return false; }
            if (current != pending.Index || list.KeyAt(current) != pending.Key)
            {
                pending = new Bookmark(null, list, current);
                int stamp = revision;
                bool accepted = Issue(list, current);
                if (stamp != revision) return false;
                if (!accepted) { Invalidate(); return false; }
                return true;
            }
            var item = list.GetItem(current);
            if (!item || !item.gameObject.activeInHierarchy || es.alreadySelecting) return true;
            if (!SelectableHere(item) || list.IndexOf(item) != current) return true;
            return Select(item, restoring);
        }

        private void LateUpdate() => RefreshSelection();

        /// <summary>Called automatically, or by a list immediately after completing a bind or layout pass.</summary>
        public void RefreshSelection()
        {
            if (!Active || issuingRequest) return;
            if (WaitingForItem) { ResolvePending(); return; }
            var es = Events;
            var go = es ? es.currentSelectedGameObject : null;
            if (retries > 0)
            {
                --retries;
                if (!go) { RestoreNow(false); return; }
                retries = 0;
            }
            if (go && go == observed && ownsSelection && Live(saved.List))
            {
                int index = saved.List.IndexOf(saved.Item);
                if (index < 0 || index >= saved.List.Count || saved.List.KeyAt(index) != saved.Key)
                {
                    if (!pointer && !manualView) Restore();
                    return;
                }
            }
            if (go && go == observed && (!ownsSelection || SelectableHere(saved.Item))) return;
            if (!go && !ownsSelection) return;
            bool lost = ownsSelection && (!go || go == observed);
            Invalidate();
            observed = go;
            if (go && go.TryGetComponent<Selectable>(out var item) && SelectableHere(item)) Track(item, false);
            else if (lost && !pointer && !manualView) RestoreNow(false);
        }

        private readonly struct Bookmark
        {
            public readonly Selectable Item;
            public readonly IVirtualFocusList List;
            public readonly string Key;
            public readonly int Index;

            public Bookmark(Selectable item, IVirtualFocusList list, int index)
            {
                Item = item;
                List = list;
                Key = list != null && index >= 0 && index < list.Count ? list.KeyAt(index) : null;
                Index = index;
            }
        }
    }
}
