using System;
using UnityEngine;

namespace ZeroEngine.UI.Toast
{
    public enum ToastAnchorHoldMode
    {
        DeferLatest = 0,
        DeferAll = 1,
        Drop = 2
    }

    [Serializable]
    public struct ToastAnchorHoldOptions
    {
        public ToastPriority MaxSuppressedPriority;
        public ToastSeverity MaxSuppressedSeverity;
        public ToastAnchorHoldMode Mode;
        public float DeferredFreshnessSeconds;
        public bool HideNonPiercingVisible;
        public Vector2 PiercingOffset;
        public int PiercingSortingOrderOverride;

        public static ToastAnchorHoldOptions Default => new ToastAnchorHoldOptions
        {
            MaxSuppressedPriority = ToastPriority.Normal,
            MaxSuppressedSeverity = ToastSeverity.Warning,
            Mode = ToastAnchorHoldMode.DeferLatest,
            DeferredFreshnessSeconds = 6f,
            HideNonPiercingVisible = true,
            PiercingOffset = Vector2.zero,
            PiercingSortingOrderOverride = 0
        };

        public bool Covers(ToastRequest request)
        {
            if (request == null) return false;
            return request.Priority <= MaxSuppressedPriority && request.Severity <= MaxSuppressedSeverity;
        }
    }

    public readonly struct ToastAnchorHoldSnapshot
    {
        public ToastAnchorHoldSnapshot(
            ToastAnchor anchor,
            int activeHoldCount,
            bool hideNonPiercingVisible,
            bool hasPiercingVisible,
            Vector2 piercingOffset,
            int piercingSortingOrderOverride)
        {
            Anchor = anchor;
            ActiveHoldCount = activeHoldCount;
            HideNonPiercingVisible = hideNonPiercingVisible;
            HasPiercingVisible = hasPiercingVisible;
            PiercingOffset = piercingOffset;
            PiercingSortingOrderOverride = piercingSortingOrderOverride;
        }

        public ToastAnchor Anchor { get; }
        public int ActiveHoldCount { get; }
        public bool IsHeld => ActiveHoldCount > 0;
        public bool HideNonPiercingVisible { get; }
        public bool HasPiercingVisible { get; }
        public Vector2 PiercingOffset { get; }
        public int PiercingSortingOrderOverride { get; }
        public bool ShouldHideContainer => IsHeld && HideNonPiercingVisible && !HasPiercingVisible;
        public bool ShouldApplyPiercingLayout => IsHeld && HasPiercingVisible;
    }

    public sealed class ToastAnchorHold : IDisposable
    {
        private readonly Action<bool> release;

        internal ToastAnchorHold(ToastAnchor anchor, Action<bool> releaseAction)
        {
            Anchor = anchor;
            release = releaseAction;
        }

        public ToastAnchor Anchor { get; }
        public bool IsReleased { get; private set; }

        public void Dispose()
        {
            Release(replayDeferred: true);
        }

        public void Cancel()
        {
            Release(replayDeferred: false);
        }

        private void Release(bool replayDeferred)
        {
            if (IsReleased) return;
            IsReleased = true;
            release?.Invoke(replayDeferred);
        }
    }

    public readonly struct ToastAnchorLayoutContext
    {
        public ToastAnchorLayoutContext(
            ToastAnchor anchor,
            Rect safeArea,
            Vector2 screenSize,
            Rect canvasRect,
            Vector2 baseAnchoredPosition,
            ToastAnchorHoldSnapshot holdState)
        {
            Anchor = anchor;
            SafeArea = safeArea;
            ScreenSize = screenSize;
            CanvasRect = canvasRect;
            BaseAnchoredPosition = baseAnchoredPosition;
            HoldState = holdState;
        }

        public ToastAnchor Anchor { get; }
        public Rect SafeArea { get; }
        public Vector2 ScreenSize { get; }
        public Rect CanvasRect { get; }
        public Vector2 BaseAnchoredPosition { get; }
        public ToastAnchorHoldSnapshot HoldState { get; }
    }

    public readonly struct ToastAnchorPlacement
    {
        public ToastAnchorPlacement(
            Vector2 anchoredPosition,
            Vector2? pivot = null,
            float alphaMultiplier = 1f,
            bool blocksRaycasts = true)
        {
            AnchoredPosition = anchoredPosition;
            Pivot = pivot;
            AlphaMultiplier = Mathf.Clamp01(alphaMultiplier);
            BlocksRaycasts = blocksRaycasts;
        }

        public Vector2 AnchoredPosition { get; }
        public Vector2? Pivot { get; }
        public float AlphaMultiplier { get; }
        public bool BlocksRaycasts { get; }
    }

    public interface IToastAnchorLayoutProvider
    {
        bool TryResolveAnchorPlacement(in ToastAnchorLayoutContext context, out ToastAnchorPlacement placement);
    }

    public static class ToastSafeAreaLayout
    {
        public static Vector2 ComputeAnchoredPosition(
            ToastAnchor anchor,
            Rect safeArea,
            Vector2 screenSize,
            Rect canvasRect,
            Vector2 edgeMargins,
            Vector2 additionalOffset)
        {
            float width = Mathf.Max(1f, screenSize.x);
            float height = Mathf.Max(1f, screenSize.y);
            Rect clampedSafe = safeArea.width > 1f && safeArea.height > 1f
                ? safeArea
                : new Rect(0f, 0f, width, height);

            float scaleX = canvasRect.width > 0f ? canvasRect.width / width : 1f;
            float scaleY = canvasRect.height > 0f ? canvasRect.height / height : 1f;

            float leftInset = Mathf.Max(0f, clampedSafe.xMin) * scaleX;
            float rightInset = Mathf.Max(0f, width - clampedSafe.xMax) * scaleX;
            float bottomInset = Mathf.Max(0f, clampedSafe.yMin) * scaleY;
            float topInset = Mathf.Max(0f, height - clampedSafe.yMax) * scaleY;

            float x = anchor switch
            {
                ToastAnchor.TopLeft or ToastAnchor.MiddleLeft or ToastAnchor.BottomLeft => leftInset + edgeMargins.x,
                ToastAnchor.TopRight or ToastAnchor.MiddleRight or ToastAnchor.BottomRight => -(rightInset + edgeMargins.x),
                _ => (leftInset - rightInset) * 0.5f
            };

            float y = anchor switch
            {
                ToastAnchor.TopLeft or ToastAnchor.TopCenter or ToastAnchor.TopRight => -(topInset + edgeMargins.y),
                ToastAnchor.BottomLeft or ToastAnchor.BottomCenter or ToastAnchor.BottomRight => bottomInset + edgeMargins.y,
                _ => (bottomInset - topInset) * 0.5f
            };

            return new Vector2(x + additionalOffset.x, y + additionalOffset.y);
        }

        public static Vector2 DefaultPivotFor(ToastAnchor anchor)
        {
            float px = anchor switch
            {
                ToastAnchor.TopLeft or ToastAnchor.MiddleLeft or ToastAnchor.BottomLeft => 0f,
                ToastAnchor.TopRight or ToastAnchor.MiddleRight or ToastAnchor.BottomRight => 1f,
                _ => 0.5f
            };

            float py = anchor switch
            {
                ToastAnchor.TopLeft or ToastAnchor.TopCenter or ToastAnchor.TopRight => 1f,
                ToastAnchor.BottomLeft or ToastAnchor.BottomCenter or ToastAnchor.BottomRight => 0f,
                _ => 0.5f
            };

            return new Vector2(px, py);
        }
    }

    public sealed class ToastSafeAreaLayoutProvider : IToastAnchorLayoutProvider
    {
        private readonly Vector2 edgeMargins;
        private readonly Func<ToastAnchor, Vector2> extraOffsetResolver;
        private readonly bool applyDefaultPivot;

        public ToastSafeAreaLayoutProvider(
            Vector2? edgeMargins = null,
            Func<ToastAnchor, Vector2> extraOffsetResolver = null,
            bool applyDefaultPivot = false)
        {
            this.edgeMargins = edgeMargins ?? new Vector2(24f, 24f);
            this.extraOffsetResolver = extraOffsetResolver;
            this.applyDefaultPivot = applyDefaultPivot;
        }

        public bool TryResolveAnchorPlacement(in ToastAnchorLayoutContext context, out ToastAnchorPlacement placement)
        {
            Vector2 extra = extraOffsetResolver != null ? extraOffsetResolver(context.Anchor) : Vector2.zero;
            if (context.HoldState.ShouldApplyPiercingLayout)
                extra += context.HoldState.PiercingOffset;

            Vector2 pos = ToastSafeAreaLayout.ComputeAnchoredPosition(
                context.Anchor,
                context.SafeArea,
                context.ScreenSize,
                context.CanvasRect,
                edgeMargins,
                extra);

            bool hidden = context.HoldState.ShouldHideContainer;
            Vector2? pivot = applyDefaultPivot ? ToastSafeAreaLayout.DefaultPivotFor(context.Anchor) : (Vector2?)null;
            placement = new ToastAnchorPlacement(pos, pivot, hidden ? 0f : 1f, !hidden);
            return true;
        }
    }
}
