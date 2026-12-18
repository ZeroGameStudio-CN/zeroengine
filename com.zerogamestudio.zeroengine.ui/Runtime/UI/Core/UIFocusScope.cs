using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using ZeroEngine.Core;

namespace ZeroEngine.UI
{
    /// <summary>
    /// One per independently navigable panel. The host owns its stack, player and input maps.
    /// A host using native uGUI movement only needs to forward manual scrolling and mode changes.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(100)]
    public sealed class UIFocusScope : MonoBehaviour, IFocusNavigationHost
    {
        private sealed class PointerState
        {
            public bool IsPointer;
        }

        private static readonly List<UIFocusScope> ActiveScopes = new();
        private static readonly ConditionalWeakTable<EventSystem, PointerState>.CreateValueCallback CreatePointerState =
            static _ => new PointerState();
        private static ConditionalWeakTable<EventSystem, PointerState> PointerStates = new();
        private static bool GlobalPointerMode;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            ActiveScopes.Clear();
            PointerStates = new ConditionalWeakTable<EventSystem, PointerState>();
            GlobalPointerMode = false;
        }

        /// <summary>Synchronizes pointer mode across all active focus scopes sharing the given EventSystem.</summary>
        public static void SetPointerMode(EventSystem eventSystem, bool isPointer)
        {
            if (eventSystem)
            {
                PointerStates.GetValue(eventSystem, CreatePointerState).IsPointer = isPointer;
            }
            else
            {
                GlobalPointerMode = isPointer;
                if (EventSystem.current)
                    PointerStates.GetValue(EventSystem.current, CreatePointerState).IsPointer = isPointer;
            }

            using var lease = UnityEngine.Pool.ListPool<UIFocusScope>.Get(out var snapshot);
            for (int i = ActiveScopes.Count - 1; i >= 0; --i)
            {
                var scope = ActiveScopes[i];
                if (!scope)
                {
                    ActiveScopes.RemoveAt(i);
                    continue;
                }
                if (!eventSystem && scope.Events)
                    PointerStates.GetValue(scope.Events, CreatePointerState).IsPointer = isPointer;
                snapshot.Add(scope);
            }

            for (int i = 0; i < snapshot.Count; ++i)
            {
                var scope = snapshot[i];
                if (!scope || !scope.isActiveAndEnabled) continue;
                if (!eventSystem || scope.Events == eventSystem)
                    scope.UsePointer(isPointer);
            }
        }

        /// <summary>Returns the last synchronized pointer mode for the given EventSystem (default false).</summary>
        public static bool GetPointerMode(EventSystem eventSystem)
        {
            var es = eventSystem ? eventSystem : EventSystem.current;
            if (es && PointerStates.TryGetValue(es, out var state))
                return state.IsPointer;
            return GlobalPointerMode;
        }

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
        UnityEngine.Object IFocusNavigationHost.EventSystemObject => Events;
        public bool NavigationHeld => holds > 0;
        public bool Active => isActiveAndEnabled && !paused && holds == 0;
        public bool NavigationVisible => Active && !pointer;
        public bool WaitingForItem => pending.List != null;
        public int Revision => revision;
        public Predicate<Selectable> Include { get; set; }
        public Func<Selectable, MoveDirection, Selectable> Preferred { get; set; }
        /// <summary>Optional priority scroll target (e.g. an external floating tooltip canvas) evaluated before panel scan.</summary>
        public Func<Transform, ScrollRect> ScrollTargetResolver { get; set; }
        /// <summary>Optional fallback scroll target (e.g. a dedicated details pane) used when selection is not in a scroll view.</summary>
        public Func<Transform, ScrollRect> FallbackScrollTargetResolver { get; set; }
        public event Action<bool> NavigationVisibilityChanged;
        public Selectable DefaultSelection { get; set; }

        public static UIFocusScope For(Transform panel)
        {
            if (!panel) throw new ArgumentNullException(nameof(panel));
            var scope = panel.TryGetComponent<UIFocusScope>(out var existing)
                ? existing : panel.gameObject.AddComponent<UIFocusScope>();
            scope.RegisterActive();
            return scope;
        }

        public void Configure(EventSystem playerEvents, bool wrap = false)
        {
            var previousEvents = Events;
            if (eventSystem != playerEvents) ClearMemory();
            eventSystem = playerEvents;
            wrapAround = wrap;
            navigation = null;
            if (previousEvents && previousEvents != Events)
                SyncOrReleaseTextGuard(previousEvents);
            RegisterActive();
            SyncPointerModeFromRegistry();
            PublishVisibility();
        }

        private void RegisterActive()
        {
            if (isActiveAndEnabled && !ActiveScopes.Contains(this))
                ActiveScopes.Add(this);
        }

        private void SyncPointerModeFromRegistry()
        {
            var es = Events;
            if (es && PointerStates.TryGetValue(es, out var state))
                pointer = state.IsPointer;
            else if (GlobalPointerMode)
                pointer = true;
        }

        private static void SyncOrReleaseTextGuard(EventSystem es)
        {
            if (ReferenceEquals(es, null)) return;
            if (!es)
            {
                UITextInputGuard.Release(es);
                return;
            }
            for (int i = 0; i < ActiveScopes.Count; ++i)
            {
                if (ActiveScopes[i] && ActiveScopes[i].Active && ActiveScopes[i].Events == es)
                {
                    UITextInputGuard.SyncEventSystemNavigation(es);
                    return;
                }
            }
            UITextInputGuard.Release(es);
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
            SyncOrReleaseTextGuard(Events);
            PublishVisibility();
        }

        public void Resume()
        {
            if (!paused) return;
            paused = false;
            Invalidate();
            EnsureScrollFocusAttached();
            PublishVisibility();
        }

        public void ClearSelection()
        {
            Invalidate();
            CancelFollows();
            var es = Events;
            if (es && !es.alreadySelecting && es.currentSelectedGameObject &&
                es.currentSelectedGameObject.TryGetComponent<Selectable>(out var item) && Owns(item))
            {
                es.SetSelectedGameObject(null);
                UITextInputGuard.SyncEventSystemNavigation(es);
            }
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

        private void OnEnable()
        {
            RegisterActive();
            SyncPointerModeFromRegistry();
            EnsureScrollFocusAttached();
            PublishVisibility();
        }

        private void OnDestroy()
        {
            ActiveScopes.Remove(this);
        }

        /// <summary>Ensures bare ScrollRects owned by this scope immediately observe wheel/drag/scrollbar takeover.</summary>
        public void EnsureScrollFocusAttached()
        {
            using var lease = UnityEngine.Pool.ListPool<ScrollRect>.Get(out var views);
            GetComponentsInChildren(false, views);
            foreach (var view in views)
            {
                if (!view || !view.content || view.GetComponentInParent<UIFocusScope>(true) != this) continue;
                if (!view.TryGetComponent<ScrollFocus>(out var follow))
                    follow = view.gameObject.AddComponent<ScrollFocus>();
                follow.BindScrollbars();
            }
        }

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
            ActiveScopes.Remove(this);
            SyncOrReleaseTextGuard(Events);
            if (!ReferenceEquals(eventSystem, null) && !eventSystem)
                UITextInputGuard.Release(eventSystem);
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
            EnsureScrollFocusAttached();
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

        /// <summary>Returns true when this scope is currently waiting for a specific virtual list index to materialize.</summary>
        public bool IsVirtualIndexPending(IVirtualFocusList list, int index) =>
            list != null && ReferenceEquals(pending.List, list) && pending.Index == index;

        /// <summary>Returns the pending requested index for the given virtual list, or -1 if none.</summary>
        public int GetPendingVirtualIndex(IVirtualFocusList list) =>
            list != null && ReferenceEquals(pending.List, list) ? pending.Index : -1;

        /// <summary>Call when a virtual list resets, sorts, or filters its underlying data so focus reconciles immediately.</summary>
        public void NotifyVirtualListChanged(IVirtualFocusList list)
        {
            if (list == null || !Active || issuingRequest) return;
            if (WaitingForItem && ReferenceEquals(pending.List, list))
            {
                ResolvePending();
                return;
            }
            if (ownsSelection && ReferenceEquals(saved.List, list))
            {
                var es = Events;
                var current = es ? es.currentSelectedGameObject : null;
                if (current && current != observed)
                    return;
                int index = saved.Item ? list.IndexOf(saved.Item) : -1;
                if (index < 0 || index >= list.Count || list.KeyAt(index) != saved.Key)
                {
                    if (!pointer && !manualView) Restore();
                }
                else
                {
                    saved = new Bookmark(saved.Item, list, index);
                    remembered[list] = saved;
                }
            }
        }

        /// <summary>Resumes directional follow when native uGUI movement changes selection on a plain or explicit control.</summary>
        public bool ObserveNativeSelection(bool hasNavigationInput)
        {
            if (!Active || !hasNavigationInput) return false;
            var es = Events;
            var go = es ? es.currentSelectedGameObject : null;
            if (!go || !go.TryGetComponent<Selectable>(out var item) || !Owns(item)) return false;
            UsePointer(false);
            RefreshSelection();
            return true;
        }

        /// <summary>Route a manual 2D scroll through priority resolver, selected list/ancestors, scrollbar, or unambiguous child list.</summary>
        public bool TryScroll(Vector2 distance)
        {
            if (!Active || distance.sqrMagnitude < .000001f) return false;
            return TryScrollInternal(distance, singleAxis: false, axisDistance: 0f);
        }

        /// <summary>Route a single-axis analog scroll (e.g. right stick Y), automatically adapting to vertical or horizontal lists.</summary>
        public bool TryScrollAxis(float distance)
        {
            if (!Active || Mathf.Approximately(distance, 0f)) return false;
            return TryScrollInternal(Vector2.up * distance, singleAxis: true, axisDistance: distance);
        }

        private bool TryScrollInternal(Vector2 distance, bool singleAxis, float axisDistance)
        {
            bool ApplyScroll(ScrollRect target) =>
                singleAxis ? ScrollFocus.ScrollByAxis(target, axisDistance) : ScrollFocus.ScrollBy(target, distance);

            var es = Events;
            var current = es ? es.currentSelectedGameObject : null;
            var selection = current && current.activeInHierarchy ? current.transform : null;

            bool MatchesAxis(ScrollRect target) =>
                singleAxis ||
                (ScrollFocus.HasOverflow(target, out bool canV, out bool canH) &&
                 ((canH && !Mathf.Approximately(distance.x, 0f)) || (canV && !Mathf.Approximately(distance.y, 0f))));

            if (ScrollTargetResolver != null)
            {
                var priority = ScrollTargetResolver(selection);
                if (priority && ScrollFocus.IsUsable(priority, scope: null) && MatchesAxis(priority))
                    return ApplyScroll(priority);
            }

            Scrollbar bar = null;
            if (selection)
            {
                if (selection.GetComponentInParent<UIFocusScope>() != this) return false;
                bar = selection.GetComponentInParent<Scrollbar>();
                bool found = false;
                for (var p = selection; p && p.IsChildOf(transform); p = p.parent)
                {
                    if (!p.TryGetComponent<ScrollRect>(out var scroll) || !ScrollFocus.IsUsable(scroll, transform)) continue;
                    bool ownsBar = bar && (scroll.verticalScrollbar == bar || scroll.horizontalScrollbar == bar);
                    if (!ownsBar && !selection.IsChildOf(scroll.content)) continue;
                    found = true;
                    if (ApplyScroll(scroll)) return true;
                }
                if (found) return false;
            }

            using var lease = UnityEngine.Pool.ListPool<ScrollRect>.Get(out var views);
            GetComponentsInChildren(false, views);
            ScrollRect only = null;
            ScrollRect descendant = null;
            int matchCount = 0;
            int descendantCount = 0;
            foreach (var view in views)
            {
                if (view.GetComponentInParent<UIFocusScope>() != this || !ScrollFocus.IsUsable(view, transform)) continue;
                if (bar && (view.verticalScrollbar == bar || view.horizontalScrollbar == bar))
                    return ApplyScroll(view);

                if (!MatchesAxis(view)) continue;

                if (selection && view.transform.IsChildOf(selection))
                {
                    descendant = view;
                    descendantCount++;
                }

                only = view;
                matchCount++;
            }

            if (descendantCount == 1) return ApplyScroll(descendant);
            if (FallbackScrollTargetResolver != null)
            {
                var fallback = FallbackScrollTargetResolver(selection);
                if (fallback && ScrollFocus.IsUsable(fallback, transform) && MatchesAxis(fallback))
                    return ApplyScroll(fallback);
            }
            return matchCount == 1 && only && ApplyScroll(only);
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
            pending = request;
            pendingOrigin = origin;
            restoring = immediate;
            deadline = Time.unscaledTime + 5f;
            if (!Issue(list, index) || revision != stamp || !NavigationVisible)
            {
                if (revision == stamp)
                {
                    pending = default;
                    pendingOrigin = null;
                    restoring = false;
                }
                return false;
            }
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
            var es = Events;
            UITextInputGuard.SyncEventSystemNavigation(es);
            if (WaitingForItem) { ResolvePending(); return; }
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
