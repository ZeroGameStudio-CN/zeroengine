using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace ZeroEngine.UI.Combat
{
    public sealed partial class StackMarkerView
    {
        private const float SlideSeconds = .18f;
        private const float EnterSeconds = .19f;
        private const float ExitSeconds = .15f;
        private const float SwitchSeconds = .075f;
        private const float StaggerSeconds = .026f;
        private const float MaxStaggerSeconds = .078f;
        private const float RowGap = 4f;

        private readonly Stack<Marker> markerPool = new();
        private readonly Stack<Counter> counterPool = new();
        private PresentationOptions options;

        private bool Animate => (options & PresentationOptions.LightMotion) != 0;
        private bool FitCurrentCount => (options & PresentationOptions.LayoutByCount) != 0;

        private Marker TakeMarker() => markerPool.Count == 0 ? new Marker(transform) : markerPool.Pop();
        private Counter TakeCounter() => counterPool.Count == 0 ? new Counter(transform) : counterPool.Pop();

        private void Recycle(Slot slot)
        {
            slot.Release();
            if (slot is Marker marker) markerPool.Push(marker);
            else counterPool.Push((Counter)slot);
        }

        private static float Fraction(double now, double start, double duration) =>
            Mathf.Clamp01((float)((now - start) / duration));

        private static float EaseOut(float t)
        {
            float remaining = 1f - t;
            return 1f - remaining * remaining * remaining;
        }

        private abstract class Slot
        {
            protected readonly RectTransform anchor;
            private CanvasGroup fade;
            private Vector2 target;
            private Vector2 from;
            private double moveAt;
            private double revealAt;
            private double exitAt;
            private float enterSeconds;
            private float exitSeconds;
            private float exitAlpha;
            private float exitScale;
            private bool pop;
            private bool settled;

            public bool Exited { get; private set; }
            public Vector2 Position => anchor.anchoredPosition;
            protected bool Revealed => !fade || fade.alpha > 0f;

            protected Slot(Transform parent, string name)
            {
                var node = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
                anchor = (RectTransform)node.transform;
                anchor.SetParent(parent, false);
                anchor.anchorMin = anchor.anchorMax = Vector2.one * .5f;
            }

            public void ShowAt(Vector2 position, bool entering, bool animate, double now, float delay, bool switching)
            {
                if (entering || !animate)
                {
                    target = from = position;
                    anchor.anchoredPosition = position;
                    moveAt = double.NegativeInfinity;
                    revealAt = now + delay;
                    enterSeconds = switching ? .12f : EnterSeconds;
                    Exited = false;
                    settled = !animate;
                    if (animate && !fade)
                    {
                        fade = anchor.gameObject.AddComponent<CanvasGroup>();
                        fade.blocksRaycasts = false;
                        fade.interactable = false;
                    }
                    if (fade) fade.alpha = animate ? 0f : 1f;
                    if (!anchor.gameObject.activeSelf) anchor.gameObject.SetActive(true);
                    return;
                }

                if (target == position) return;
                from = anchor.anchoredPosition;
                if (pop) from.y += EnterOffset(EaseOut(Fraction(now, revealAt, enterSeconds)));
                target = position;
                moveAt = now;
                settled = false;
            }

            protected void UsePop(bool value) => pop = value;

            public void Depart(double now, float duration)
            {
                if (Exited || !Revealed)
                {
                    Exited = true;
                    return;
                }

                exitAt = now;
                exitSeconds = duration;
                exitAlpha = fade ? fade.alpha : 1f;
                exitScale = anchor.localScale.x;
            }

            public void Advance(double now, bool departing)
            {
                if (!fade || Exited || (!departing && settled)) return;
                if (departing)
                {
                    float t = Fraction(now, exitAt, exitSeconds);
                    fade.alpha = exitAlpha * (1f - t);
                    SetScale(Mathf.Lerp(exitScale, pop ? .84f : 1f, t));
                    Exited = t >= 1f;
                    return;
                }

                float slide = EaseOut(Fraction(now, moveAt, SlideSeconds));
                float entering = Fraction(now, revealAt, enterSeconds);
                var position = Vector2.LerpUnclamped(from, target, slide);
                float alpha = EaseOut(entering);
                if (pop)
                {
                    const float peak = .60f;
                    float scale = entering < peak
                        ? Mathf.Lerp(.84f, 1.09f, EaseOut(entering / peak))
                        : Mathf.Lerp(1.09f, 1f, (entering - peak) / (1f - peak));
                    SetScale(scale);
                    position.y -= EnterOffset(alpha);
                }
                if (anchor.anchoredPosition != position) anchor.anchoredPosition = position;
                if (fade.alpha != alpha) fade.alpha = alpha;
                settled = slide >= 1f && entering >= 1f;
            }

            private static float EnterOffset(float alpha) => 3f * (1f - alpha);

            private void SetScale(float scale)
            {
                var next = new Vector3(scale, scale, 1f);
                if (anchor.localScale != next) anchor.localScale = next;
            }

            public virtual void IncludeBounds(ref LayoutBounds bounds)
            {
                var center = anchor.anchoredPosition;
                var extent = Vector2.one * (MarkSize * .5f * anchor.localScale.x);
                bounds.Include(center - extent, center + extent);
            }
            public virtual void Place(StackMarkerView owner, Camera camera, Camera canvasCamera, float depth) { }

            public virtual void Release()
            {
                Exited = false;
                if (!anchor) return;
                SetScale(1f);
                if (fade) fade.alpha = 1f;
                if (anchor.gameObject.activeSelf) anchor.gameObject.SetActive(false);
            }
        }

        private sealed class Counter : Slot
        {
            private readonly TextMeshProUGUI text;
            private string displayed;
            private string pending;
            private string capacityText;
            private float labelWidth;
            private double changedAt;
            private float previousAlpha;
            private int lastCount;

            public Counter(Transform parent) : base(parent, "Stack Count")
            {
                text = anchor.gameObject.AddComponent<TextMeshProUGUI>();
                anchor.pivot = new Vector2(0f, .5f);
                anchor.sizeDelta = new Vector2(128f, 28f);
                text.fontSize = 22;
                text.alignment = TextAlignmentOptions.MidlineLeft;
                text.textWrappingMode = TextWrappingModes.NoWrap;
                text.raycastTarget = false;
            }

            public void Bind(int count, string maximum, System.Func<int, string> formatter, bool animate, double now)
            {
                if (capacityText != maximum)
                {
                    capacityText = maximum;
                    labelWidth = text.GetPreferredValues("×" + maximum).x;
                }

                if (lastCount == count) return;
                lastCount = count;
                string value = "×" + FormatCount(count, formatter);
                if (displayed == null || !animate)
                {
                    pending = null;
                    SetText(value);
                    text.alpha = 1f;
                }
                else if ((pending ?? displayed) != value)
                {
                    pending = value;
                    changedAt = now;
                    previousAlpha = text.alpha;
                }
            }

            private void SetText(string value)
            {
                if (displayed == value) return;
                displayed = value;
                text.text = value;
            }

            public void AdvanceNumber(double now)
            {
                if (pending == null) return;
                float t = Fraction(now, changedAt, .15f);
                if (t < .5f) text.alpha = previousAlpha * (1f - t * 2f);
                else
                {
                    SetText(pending);
                    text.alpha = EaseOut(t * 2f - 1f);
                    if (t >= 1f) pending = null;
                }
            }

            public void IncludeBounds(Vector2 at, ref LayoutBounds bounds)
            {
                var halfHeight = anchor.sizeDelta.y * .5f;
                bounds.Include(at - new Vector2(0f, halfHeight),
                    at + new Vector2(Mathf.Max(labelWidth, text.preferredWidth), halfHeight));
            }

            public override void IncludeBounds(ref LayoutBounds bounds) => IncludeBounds(anchor.anchoredPosition, ref bounds);

            public override void Release()
            {
                base.Release();
                displayed = null;
                pending = null;
                lastCount = 0;
                if (text) text.alpha = 1f;
            }
        }
    }
}
