using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ZeroEngine.UI.Combat
{
    [DisallowMultipleComponent, RequireComponent(typeof(RectTransform))]
    public sealed partial class StackMarkerView : MonoBehaviour
    {
        private const int AutomaticMarkerLimit = 5;
        private const int DefaultMarksPerLine = 4;
        private const int MaxPerStackColumns = 6;

        public const int MaxMarksPerRow = 8;

        private const float MarkSize = 24f;
        private const float MarkSpacing = 26f;
        private const float LineSpacing = 27f;

        public enum LayoutMode
        {
            Automatic,
            PerStack,
            Wrapped,
            IconWithCount
        }

        [Flags]
        public enum PresentationOptions
        {
            None = 0,
            LightMotion = 1,
            LayoutByCount = 2
        }

        public readonly struct Row
        {
            public string Key { get; }
            public Sprite Icon { get; }
            public GameObject Prefab { get; }
            public int Count { get; }
            public int Capacity { get; }
            public LayoutMode Mode { get; }
            public int MarksPerLine { get; }
            public GameObject GainFeedback { get; }
            public GameObject SpendFeedback { get; }

            public Row(string key, Sprite icon, int count, int capacity, LayoutMode mode = LayoutMode.Automatic,
                int marksPerLine = DefaultMarksPerLine, GameObject prefab = null, GameObject gainFeedback = null, GameObject spendFeedback = null)
            {
                Key = key;
                Icon = icon;
                Prefab = prefab;
                Count = count;
                Capacity = capacity;
                Mode = mode;
                MarksPerLine = marksPerLine == 0 ? DefaultMarksPerLine : Mathf.Clamp(marksPerLine, 1, MaxMarksPerRow);
                GainFeedback = gainFeedback;
                SpendFeedback = spendFeedback;
            }

            public Row WithCount(int count) => WithCounts(count, Capacity);

            public Row WithCounts(int count, int capacity) =>
                new(Key, Icon, count, capacity, Mode, MarksPerLine, Prefab, GainFeedback, SpendFeedback);
        }

        public event Action<GameObject, Vector3> FeedbackRequested;

        private readonly struct Cue
        {
            public readonly GameObject Prefab;
            public readonly Vector2 Offset;

            public Cue(GameObject prefab, Vector2 offset)
            {
                Prefab = prefab;
                Offset = offset;
            }
        }

        private struct LayoutBounds
        {
            public Vector2 Min { get; private set; }
            public Vector2 Max { get; private set; }
            private bool hasValue;

            public void Include(Vector2 min, Vector2 max)
            {
                Min = hasValue ? Vector2.Min(Min, min) : min;
                Max = hasValue ? Vector2.Max(Max, max) : max;
                hasValue = true;
            }

            public void IncludeMarker(Vector2 position)
            {
                var radius = Vector2.one * (MarkSize * .5f);
                Include(position - radius, position + radius);
            }
        }

        private readonly List<VisualRow> views = new();
        private readonly HashSet<string> seenKeys = new(StringComparer.Ordinal);
        private readonly Queue<Cue> cues = new();
        private Func<GameObject, IEnumerable<IDisposable>> acquirePrefabLifetimes;
        private Func<int, string> formatCount;
        private Canvas canvas;
        private Transform worldRoot;
        private Transform stagingRoot;
        private LayoutBounds layoutBounds;
        private int visibleRows;

        public static StackMarkerView Create(Canvas canvas, string name = "Stack Markers",
            Func<GameObject, IEnumerable<IDisposable>> acquirePrefabLifetimes = null, Func<int, string> formatCount = null)
            => Create(canvas, PresentationOptions.None, name, acquirePrefabLifetimes, formatCount);

        public static StackMarkerView Create(Canvas canvas, PresentationOptions options, string name = "Stack Markers",
            Func<GameObject, IEnumerable<IDisposable>> acquirePrefabLifetimes = null, Func<int, string> formatCount = null)
        {
            if (!canvas) throw new ArgumentNullException(nameof(canvas));

            var target = canvas.rootCanvas;
            var frame = (RectTransform)target.transform;
            var container = new GameObject(name, typeof(RectTransform)) { layer = target.gameObject.layer };
            container.SetActive(false);
            var rect = (RectTransform)container.transform;
            rect.SetParent(frame, false);
            rect.anchorMin = rect.anchorMax = frame.pivot;
            rect.sizeDelta = Vector2.zero;
            var view = container.AddComponent<StackMarkerView>();
            view.canvas = target;
            view.options = options;
            view.acquirePrefabLifetimes = acquirePrefabLifetimes;
            view.formatCount = formatCount;
            return view;
        }

        public void SetRows(IReadOnlyList<Row> rows)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));

            seenKeys.Clear();
            layoutBounds = default;
            double now = Animate ? Time.unscaledTimeAsDouble : 0d;
            int usedLines = 0;
            visibleRows = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Capacity < 1 || row.Count <= 0 || (!row.Prefab && !row.Icon)) continue;

                var key = !string.IsNullOrEmpty(row.Key) && seenKeys.Add(row.Key) ? row.Key : null;
                var visual = UseVisualRow(key);
                var count = Mathf.Min(row.Capacity, row.Count);
                var previousPosition = Animate ? visual.LastVisibleMark : visual.LastMark;
                float rowOffset = Animate ? (visibleRows - 1) * RowGap : 0f;
                var plan = new LayoutPlan(row, count, usedLines, formatCount, FitCurrentCount, rowOffset);
                visual.Draw(this, row, plan, count, formatCount, now, ref layoutBounds);

                var lastMark = plan.Position(count - 1);
                if (key != null)
                {
                    if (count > visual.Count) RequestFeedback(row.GainFeedback, lastMark);
                    else if (count < visual.Count) RequestFeedback(row.SpendFeedback, previousPosition);
                }
                visual.Count = count;
                visual.LastMark = lastMark;
                visual.SpendFeedback = row.SpendFeedback;
                usedLines += plan.Lines;
            }

            bool hasDepartures = false;
            for (int i = visibleRows; i < views.Count; i++)
            {
                var visual = views[i];
                if (visual.Key != null) RequestFeedback(visual.SpendFeedback, Animate ? visual.LastVisibleMark : visual.LastMark);
                visual.Dismiss(this, now);
                hasDepartures |= visual.HasDepartures;
            }

            if (visibleRows == 0 && !hasDepartures)
            {
                SetVisible(false);
                ReleaseWorldRoot();
            }
        }

        private VisualRow UseVisualRow(string key)
        {
            // A new row may take a free slot, but must leave existing keyed rows available for this snapshot.
            int free = -1;
            for (int i = visibleRows; i < views.Count; i++)
            {
                var candidate = views[i];
                if (string.Equals(candidate.Key, key, StringComparison.Ordinal) &&
                    (key != null || candidate.Count > 0 || !candidate.HasDepartures)) return UseSlot(i);
                if (candidate.Key == null && !candidate.HasDepartures && free < 0) free = i;
            }

            if (free < 0)
            {
                free = views.Count;
                views.Add(new VisualRow());
            }
            var visual = UseSlot(free);
            visual.Clear(this);
            visual.Key = key;
            return visual;
        }

        private VisualRow UseSlot(int index)
        {
            var view = views[index];
            views[index] = views[visibleRows];
            views[visibleRows++] = view;
            return view;
        }

        public void Place(Camera camera, Vector3 worldAnchor, float verticalOffset = 0f)
        {
            var bounds = layoutBounds;
            bool hasDepartures = false;
            if (Animate)
            {
                double now = Time.unscaledTimeAsDouble;
                foreach (var row in views) hasDepartures |= row.Advance(this, now, ref bounds);
            }

            bool show = visibleRows > 0 || hasDepartures;
            if ((!show && cues.Count == 0) || !camera || !camera.isActiveAndEnabled)
            {
                Hide();
                if (!show) ReleaseWorldRoot();
                return;
            }

            if (!canvas)
            {
                var parentCanvas = GetComponentInParent<Canvas>(true);
                if (parentCanvas) canvas = parentCanvas.rootCanvas;
            }

            if (!canvas || !canvas.isActiveAndEnabled || transform.parent is not RectTransform frame)
            {
                Hide();
                return;
            }

            var screenPoint = camera.WorldToScreenPoint(worldAnchor);
            var canvasCamera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            if (screenPoint.z <= 0f ||
                !RectTransformUtility.ScreenPointToLocalPointInRectangle(frame, screenPoint, canvasCamera, out var local) ||
                !frame.rect.Contains(local))
            {
                Hide();
                return;
            }

            foreach (var cue in cues) bounds.IncludeMarker(cue.Offset);
            FitToFrame(frame.rect, local, verticalOffset, bounds);
            if (show && !gameObject.activeSelf) gameObject.SetActive(true);
            int drawRows = Animate ? views.Count : visibleRows;
            for (int i = 0; i < drawRows; i++)
                views[i].Place(this, camera, canvasCamera, screenPoint.z);

            SetVisible(show);
            PlayFeedback(camera, canvasCamera, screenPoint.z);
            if (!show) ReleaseWorldRoot();
        }

        private void FitToFrame(Rect frame, Vector2 anchor, float verticalOffset, LayoutBounds bounds)
        {
            var size = bounds.Max - bounds.Min;
            var scale = Mathf.Min(1f, Mathf.Min(frame.width / size.x, frame.height / size.y));
            var y = Mathf.Round(anchor.y) + verticalOffset;

            var position = new Vector3(
                Mathf.Clamp(Mathf.Round(anchor.x), frame.xMin - bounds.Min.x * scale, frame.xMax - bounds.Max.x * scale),
                Mathf.Clamp(y, frame.yMin - bounds.Min.y * scale, frame.yMax - bounds.Max.y * scale),
                0f);
            if (transform.localPosition != position) transform.localPosition = position;
            var localScale = new Vector3(scale, scale, 1f);
            if (transform.localScale != localScale) transform.localScale = localScale;
            if (worldRoot && worldRoot.localScale.x != scale) worldRoot.localScale = Vector3.one * scale;
        }

        public void Hide()
        {
            cues.Clear();
            SetVisible(false);
        }

        public void ClearRows()
        {
            Hide();
            ReleaseRows();
        }

        private void OnDisable()
        {
            if (worldRoot) worldRoot.gameObject.SetActive(false);
        }

        private void OnDestroy() => ReleaseRows();

        private void ReleaseRows()
        {
            foreach (var row in views) row.Clear(this);
            visibleRows = 0;
            layoutBounds = default;
            cues.Clear();
            ReleaseWorldRoot();
        }

        private void ReleaseWorldRoot()
        {
            if (!worldRoot) return;
            var root = worldRoot.gameObject;
            worldRoot = null;
            root.SetActive(false);
            Destroy(root);
        }

        private void SetVisible(bool visible)
        {
            if (gameObject.activeSelf != visible) gameObject.SetActive(visible);
            if (worldRoot && worldRoot.gameObject.activeSelf != visible) worldRoot.gameObject.SetActive(visible);
        }

        private void RequestFeedback(GameObject prefab, Vector2 offset)
        {
            if (prefab && FeedbackRequested != null) cues.Enqueue(new Cue(prefab, offset));
        }

        private void PlayFeedback(Camera camera, Camera canvasCamera, float depth)
        {
            if (cues.Count == 0) return;
            var handlers = FeedbackRequested?.GetInvocationList();
            if (handlers == null)
            {
                cues.Clear();
                return;
            }

            for (int pending = cues.Count; pending > 0 && cues.Count > 0; pending--)
            {
                var cue = cues.Dequeue();
                var point = AtDepth(camera, canvasCamera, depth, transform.TransformPoint(cue.Offset));
                foreach (var handler in handlers)
                {
                    try { ((Action<GameObject, Vector3>)handler)(cue.Prefab, point); }
                    catch (Exception exception) { Debug.LogException(exception, this); }
                }
            }
        }

        private Transform GetWorldRoot()
        {
            if (worldRoot) return worldRoot;
            var container = new GameObject("World Stack Markers");
            container.SetActive(false);
            worldRoot = container.transform;
            worldRoot.localScale = Vector3.one * transform.localScale.x;
            return worldRoot;
        }

        private Transform GetStagingRoot()
        {
            if (stagingRoot) return stagingRoot;
            var container = new GameObject("Stack Marker Prefab Staging");
            container.SetActive(false);
            stagingRoot = container.transform;
            stagingRoot.SetParent(transform, false);
            return stagingRoot;
        }

        private static bool IsWorldPrefab(GameObject prefab) => prefab &&
            (prefab.transform is not RectTransform ||
             (prefab.TryGetComponent<Canvas>(out var ownCanvas) && ownCanvas.renderMode == RenderMode.WorldSpace));

        private static Vector3 AtDepth(Camera camera, Camera canvasCamera, float depth, Vector3 canvasPoint)
        {
            var screen = RectTransformUtility.WorldToScreenPoint(canvasCamera, canvasPoint);
            return camera.ScreenToWorldPoint(new Vector3(screen.x, screen.y, depth));
        }

        private static string FormatCount(int count, Func<int, string> formatter) =>
            formatter?.Invoke(count) ?? count.ToString();

        private readonly struct LayoutPlan
        {
            private const float CounterWidth = 114f;
            public readonly int Lines;
            public readonly bool Compact;
            public readonly string CapacityText;
            private readonly int columns;
            private readonly int capacity;
            private readonly int firstLine;
            private readonly float rowOffset;
            private readonly int extraLines;
            private readonly int splitAfter;
            private readonly float counterWidth;

            public LayoutPlan(Row row, int count, int firstLine, Func<int, string> formatter,
                bool fitCurrentCount, float rowOffset)
            {
                Lines = 1;
                this.firstLine = firstLine;
                this.rowOffset = rowOffset;
                capacity = fitCurrentCount ? count : row.Capacity;
                Compact = row.Mode == LayoutMode.IconWithCount ||
                    (row.Mode == LayoutMode.Automatic && capacity > AutomaticMarkerLimit);

                var balancedLines = (capacity - 1) / MaxPerStackColumns + 1;
                columns = row.Mode switch
                {
                    LayoutMode.PerStack => capacity / balancedLines,
                    LayoutMode.Wrapped => row.MarksPerLine,
                    _ => capacity
                };
                extraLines = row.Mode == LayoutMode.PerStack ? capacity % balancedLines : 0;
                splitAfter = columns * extraLines + extraLines;
                CapacityText = Compact ? FormatCount(row.Capacity, formatter) : null;
                counterWidth = Compact ? Mathf.Min(CounterWidth, 15f + CapacityText.Length * 13f) : 0f;
                if (!Compact) Lines = LocateLine(count - 1, out _, out _) + 1;
            }

            public Vector2 Position(int index)
            {
                if (Compact) return new Vector2(-counterWidth * .5f, firstLine * LineSpacing + rowOffset);
                int line = LocateLine(index, out var column, out var lineCapacity);
                return new Vector2((column - (lineCapacity - 1) * .5f) * MarkSpacing,
                    (firstLine + line) * LineSpacing + rowOffset);
            }

            private int LocateLine(int index, out int column, out int lineCapacity)
            {
                if (index < splitAfter)
                {
                    lineCapacity = columns + 1;
                    column = index % lineCapacity;
                    return index / lineCapacity;
                }

                int relative = index - splitAfter;
                column = relative % columns;
                lineCapacity = Mathf.Min(columns, capacity - (index - column));
                return extraLines + relative / columns;
            }

            public Vector2 LabelPosition => Position(0) + new Vector2(MarkSize * .5f + 4f, 0f);
        }

        private sealed class VisualRow
        {
            private readonly List<Marker> marks = new();
            private readonly List<Slot> departing = new();
            private Counter label;
            private bool compact;

            public string Key { get; set; }
            public int Count { get; set; }
            public Vector2 LastMark { get; set; }
            public GameObject SpendFeedback { get; set; }
            public bool HasDepartures => departing.Count != 0;
            public Vector2 LastVisibleMark => marks.Count > 0 ? marks[^1].Position : LastMark;

            public void Draw(StackMarkerView owner, Row row, LayoutPlan plan, int count, Func<int, string> formatter,
                double now, ref LayoutBounds bounds)
            {
                bool switching = owner.Animate && marks.Count > 0 && compact != plan.Compact;
                compact = plan.Compact;
                float exit = switching ? SwitchSeconds : ExitSeconds;
                float delay = switching ? SwitchSeconds : 0f;
                if (switching)
                {
                    // An earlier debit in this row can still be fading. Finish it before showing the other format.
                    foreach (var slot in departing) slot.Depart(now, SwitchSeconds);
                    RemoveMarks(owner, 0, now, exit);
                }

                int needed = compact ? 1 : count;
                RemoveMarks(owner, needed, now, exit);
                int newStart = marks.Count;
                for (int i = 0; i < needed; i++)
                {
                    bool entering = i >= newStart;
                    if (entering) marks.Add(owner.TakeMarker());
                    var marker = marks[i];
                    var position = plan.Position(i);
                    marker.Bind(row.Icon, row.Prefab);
                    float stagger = entering ? Mathf.Min(MaxStaggerSeconds, (i - newStart) * StaggerSeconds) : 0f;
                    marker.ShowAt(position, entering, owner.Animate, now, delay + stagger, switching);
                    bounds.IncludeMarker(position);
                }

                if (!compact)
                {
                    RemoveLabel(owner, now, exit);
                    return;
                }

                bool newLabel = label == null;
                label ??= owner.TakeCounter();
                label.Bind(count, plan.CapacityText, formatter, owner.Animate, now);
                label.ShowAt(plan.LabelPosition, newLabel, owner.Animate, now, delay, switching);
                label.IncludeBounds(plan.LabelPosition, ref bounds);
            }

            private void RemoveMarks(StackMarkerView owner, int keep, double now, float duration)
            {
                for (int i = marks.Count - 1; i >= keep; i--)
                {
                    Retire(owner, marks[i], now, duration);
                    marks.RemoveAt(i);
                }
            }

            private void RemoveLabel(StackMarkerView owner, double now, float duration)
            {
                if (label == null) return;
                Retire(owner, label, now, duration);
                label = null;
            }

            private void Retire(StackMarkerView owner, Slot slot, double now, float duration)
            {
                if (owner.Animate)
                {
                    slot.Depart(now, duration);
                    if (!slot.Exited)
                    {
                        departing.Add(slot);
                        return;
                    }
                }
                owner.Recycle(slot);
            }

            public bool Advance(StackMarkerView owner, double now, ref LayoutBounds bounds)
            {
                foreach (var marker in marks)
                {
                    marker.Advance(now, false);
                    marker.IncludeBounds(ref bounds);
                }
                if (label != null)
                {
                    label.Advance(now, false);
                    label.AdvanceNumber(now);
                    label.IncludeBounds(ref bounds);
                }

                for (int i = departing.Count - 1; i >= 0; i--)
                {
                    var slot = departing[i];
                    slot.Advance(now, true);
                    if (slot.Exited)
                    {
                        owner.Recycle(slot);
                        departing.RemoveAt(i);
                    }
                    else slot.IncludeBounds(ref bounds);
                }

                return HasDepartures;
            }

            public void Place(StackMarkerView owner, Camera camera, Camera canvasCamera, float depth)
            {
                foreach (var marker in marks) marker.Place(owner, camera, canvasCamera, depth);
                foreach (var slot in departing) slot.Place(owner, camera, canvasCamera, depth);
            }

            public void Dismiss(StackMarkerView owner, double now)
            {
                RemoveMarks(owner, 0, now, ExitSeconds);
                RemoveLabel(owner, now, ExitSeconds);
                Key = null;
                Count = 0;
                SpendFeedback = null;
            }

            public void Clear(StackMarkerView owner)
            {
                foreach (var marker in marks) owner.Recycle(marker);
                marks.Clear();
                if (label != null) owner.Recycle(label);
                label = null;
                foreach (var slot in departing) owner.Recycle(slot);
                departing.Clear();
                Key = null;
                Count = 0;
                SpendFeedback = null;
            }
        }

        private sealed class Marker : Slot
        {
            private Image image;
            private Sprite icon;
            private GameObject template;
            private GameObject instance;
            private List<IDisposable> lifetimes;
            private bool world;
            private bool failed;

            public Marker(Transform parent) : base(parent, "Stack Marker")
            {
                anchor.sizeDelta = Vector2.one * MarkSize;
                UsePop(true);
            }

            public void Bind(Sprite sprite, GameObject prefab)
            {
                if (template != prefab)
                {
                    DestroyPrefab();
                    template = prefab;
                    world = IsWorldPrefab(prefab);
                    failed = false;
                }

                icon = sprite;
                if (!template || failed) ShowSprite();
                else if (image && image.enabled) image.enabled = false;
            }

            public override void Place(StackMarkerView owner, Camera camera, Camera canvasCamera, float depth)
            {
                if (!template || failed) return;
                if (world && !Revealed) return;
                if (!instance)
                {
                    // A prefab can destroy its own root. Its leases still belong to the old instance.
                    DestroyPrefab();
                    try { CreatePrefab(owner); }
                    catch (Exception exception)
                    {
                        DestroyPrefab();
                        failed = true;
                        Debug.LogException(exception, owner);
                        ShowSprite();
                        return;
                    }
                }
                if (world) instance.transform.position = AtDepth(camera, canvasCamera, depth, anchor.position);
                if (!instance.activeSelf) instance.SetActive(true);
            }

            private void CreatePrefab(StackMarkerView owner)
            {
                // Acquire the lease before a new prefab can play or return itself to a pool.
                instance = Instantiate(template, owner.GetStagingRoot(), false);
                instance.SetActive(false);
                var acquired = owner.acquirePrefabLifetimes?.Invoke(instance);
                if (acquired != null)
                    foreach (var lifetime in acquired)
                        if (lifetime != null)
                            (lifetimes ??= new List<IDisposable>()).Add(lifetime);

                instance.transform.SetParent(world ? owner.GetWorldRoot() : anchor, false);
                if (world) return;

                var rect = (RectTransform)instance.transform;
                // Resolve stretched anchors against the marker slot before switching to centered anchors.
                var size = rect.rect.size;
                rect.anchorMin = rect.anchorMax = Vector2.one * .5f;
                rect.sizeDelta = size;

                var scale = rect.localScale;
                var rotation = rect.localRotation;
                var widthAxis = rotation * new Vector3(size.x * scale.x, 0f, 0f);
                var heightAxis = rotation * new Vector3(0f, size.y * scale.y, 0f);
                var width = Mathf.Abs(widthAxis.x) + Mathf.Abs(heightAxis.x);
                var height = Mathf.Abs(widthAxis.y) + Mathf.Abs(heightAxis.y);
                var fit = Mathf.Min(1f, Mathf.Min(MarkSize / width, MarkSize / height));

                rect.localScale = scale * fit;
                var center = rotation * Vector3.Scale(rect.rect.center, rect.localScale);
                rect.anchoredPosition = -center;
                foreach (var graphic in instance.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;
            }

            private void ShowSprite()
            {
                if (!icon)
                {
                    if (image) image.enabled = false;
                    return;
                }
                if (!image)
                {
                    image = anchor.gameObject.AddComponent<Image>();
                    image.raycastTarget = false;
                    image.preserveAspect = true;
                }
                if (image.sprite != icon) image.sprite = icon;
                if (!image.enabled) image.enabled = true;
            }

            public override void Release()
            {
                DestroyPrefab();
                template = null;
                icon = null;
                failed = false;
                if (image) image.sprite = null;
                base.Release();
            }

            private void DestroyPrefab()
            {
                if (instance && instance.activeSelf) instance.SetActive(false);
                if (lifetimes != null)
                {
                    foreach (var lifetime in lifetimes)
                    {
                        try { lifetime.Dispose(); }
                        catch (Exception exception) { Debug.LogException(exception); }
                    }
                    lifetimes.Clear();
                }
                if (instance) Destroy(instance);
                instance = null;
            }
        }
    }
}
