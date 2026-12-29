using System;
using UnityEngine;

namespace ZeroEngine.UI.Danmaku
{
    /// <summary>Placement lane type for a danmaku message.</summary>
    public enum DanmakuTrackMode : byte
    {
        ScrollRightToLeft = 0,
        TopFixed = 1,
        BottomFixed = 2
    }

    /// <summary>Clock domain used to advance danmaku motion and fixed-track timers.</summary>
    public enum DanmakuClockMode : byte
    {
        Unscaled = 0,
        Scaled = 1
    }

    /// <summary>Behavior when every track for a message's lane mode is currently occupied or unsafe.</summary>
    public enum DanmakuOverflowPolicy : byte
    {
        QueueThenDropOldest = 0,
        FallbackOldestTrack = 1
    }

    /// <summary>Immutable danmaku presentation request. Untrusted user text defaults to <c>AllowRichText = false</c>.</summary>
    public readonly struct DanmakuMessage
    {
        public DanmakuMessage(string text)
            : this(text, Color.white, DanmakuTrackMode.ScrollRightToLeft, 0f, false, 0f, string.Empty, Color.white)
        {
        }

        public DanmakuMessage(
            string text,
            Color color,
            DanmakuTrackMode trackMode = DanmakuTrackMode.ScrollRightToLeft,
            float fontSizeOverride = 0f,
            bool allowRichText = false,
            float durationOverrideSeconds = 0f)
            : this(text, color, trackMode, fontSizeOverride, allowRichText, durationOverrideSeconds, string.Empty, color)
        {
        }

        public DanmakuMessage(
            string text,
            Color color,
            DanmakuTrackMode trackMode,
            float fontSizeOverride,
            bool allowRichText,
            float durationOverrideSeconds,
            string senderPrefix,
            Color senderPrefixColor)
        {
            Text = text ?? string.Empty;
            Color = color;
            TrackMode = trackMode;
            FontSizeOverride = fontSizeOverride;
            AllowRichText = allowRichText;
            DurationOverrideSeconds = durationOverrideSeconds;
            SenderPrefix = senderPrefix ?? string.Empty;
            SenderPrefixColor = senderPrefixColor;
        }

        public string Text { get; }
        public Color Color { get; }
        public DanmakuTrackMode TrackMode { get; }
        public float FontSizeOverride { get; }
        public bool AllowRichText { get; }
        public float DurationOverrideSeconds { get; }
        public string SenderPrefix { get; }
        public Color SenderPrefixColor { get; }

        public bool HasText => !string.IsNullOrEmpty(Text);
        public bool HasSenderPrefix => !string.IsNullOrEmpty(SenderPrefix);
    }

    /// <summary>Configuration for <see cref="DanmakuTrackScheduler"/> and <see cref="DanmakuOverlay"/>.</summary>
    [Serializable]
    public sealed class DanmakuSettings
    {
        public int MaxScrollTracks = 8;
        public int MaxTopFixedTracks = 2;
        public int MaxBottomFixedTracks = 2;
        public float TrackHeight = 40f;
        public float TopPadding = 16f;
        public float BottomPadding = 16f;
        public float HorizontalSpawnMargin = 32f;
        public float BaseScrollDurationSeconds = 8f;
        public float MinDurationMultiplier = 0.6f;
        public float MaxDurationMultiplier = 1.8f;
        public float WidthForMaxDuration = 600f;
        public float FixedDurationSeconds = 4f;
        public float MinHorizontalGap = 50f;
        public float DefaultFontSize = 28f;
        public float PlaybackSpeed = 1f;
        public DanmakuClockMode ClockMode = DanmakuClockMode.Unscaled;
        public DanmakuOverflowPolicy OverflowPolicy = DanmakuOverflowPolicy.QueueThenDropOldest;
        public int MaxPendingQueue = 64;
        public float MaxPendingWaitSeconds = 5f;
        public int MaxActiveItems = 128;
        public bool UseSafeArea = true;

        public DanmakuSettings Clone()
        {
            return new DanmakuSettings
            {
                MaxScrollTracks = MaxScrollTracks,
                MaxTopFixedTracks = MaxTopFixedTracks,
                MaxBottomFixedTracks = MaxBottomFixedTracks,
                TrackHeight = TrackHeight,
                TopPadding = TopPadding,
                BottomPadding = BottomPadding,
                HorizontalSpawnMargin = HorizontalSpawnMargin,
                BaseScrollDurationSeconds = BaseScrollDurationSeconds,
                MinDurationMultiplier = MinDurationMultiplier,
                MaxDurationMultiplier = MaxDurationMultiplier,
                WidthForMaxDuration = WidthForMaxDuration,
                FixedDurationSeconds = FixedDurationSeconds,
                MinHorizontalGap = MinHorizontalGap,
                DefaultFontSize = DefaultFontSize,
                PlaybackSpeed = PlaybackSpeed,
                ClockMode = ClockMode,
                OverflowPolicy = OverflowPolicy,
                MaxPendingQueue = MaxPendingQueue,
                MaxPendingWaitSeconds = MaxPendingWaitSeconds,
                MaxActiveItems = MaxActiveItems,
                UseSafeArea = UseSafeArea
            };
        }

        public void SanitizeInPlace()
        {
            MaxScrollTracks = Math.Max(0, MaxScrollTracks);
            MaxTopFixedTracks = Math.Max(0, MaxTopFixedTracks);
            MaxBottomFixedTracks = Math.Max(0, MaxBottomFixedTracks);
            TrackHeight = IsFinitePositive(TrackHeight) ? TrackHeight : 40f;
            TopPadding = IsFiniteNonNegative(TopPadding) ? TopPadding : 0f;
            BottomPadding = IsFiniteNonNegative(BottomPadding) ? BottomPadding : 0f;
            HorizontalSpawnMargin = IsFiniteNonNegative(HorizontalSpawnMargin) ? HorizontalSpawnMargin : 0f;
            BaseScrollDurationSeconds = IsFinitePositive(BaseScrollDurationSeconds) ? BaseScrollDurationSeconds : 8f;
            MinDurationMultiplier = IsFinitePositive(MinDurationMultiplier) ? MinDurationMultiplier : 0.6f;
            MaxDurationMultiplier = IsFinitePositive(MaxDurationMultiplier) ? MaxDurationMultiplier : 1.8f;
            if (MaxDurationMultiplier < MinDurationMultiplier)
                MaxDurationMultiplier = MinDurationMultiplier;
            WidthForMaxDuration = IsFinitePositive(WidthForMaxDuration) ? WidthForMaxDuration : 600f;
            FixedDurationSeconds = IsFinitePositive(FixedDurationSeconds) ? FixedDurationSeconds : 4f;
            MinHorizontalGap = IsFiniteNonNegative(MinHorizontalGap) ? MinHorizontalGap : 0f;
            DefaultFontSize = IsFinitePositive(DefaultFontSize) ? DefaultFontSize : 28f;
            PlaybackSpeed = IsFiniteNonNegative(PlaybackSpeed) ? PlaybackSpeed : 0f;
            MaxPendingQueue = Math.Max(0, MaxPendingQueue);
            MaxPendingWaitSeconds = IsFiniteNonNegative(MaxPendingWaitSeconds) ? MaxPendingWaitSeconds : 0f;
            MaxActiveItems = Math.Max(1, MaxActiveItems);
        }

        internal static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        internal static bool IsFinitePositive(float value)
        {
            return IsFinite(value) && value > 0f;
        }

        internal static bool IsFiniteNonNegative(float value)
        {
            return IsFinite(value) && value >= 0f;
        }
    }

    /// <summary>Scheduled placement returned when a danmaku item is admitted onto a track.</summary>
    public readonly struct DanmakuPlacement
    {
        public DanmakuPlacement(
            int itemId,
            DanmakuTrackMode trackMode,
            int trackIndex,
            float startX,
            float endX,
            float currentX,
            float y,
            float measuredWidth,
            float durationSeconds,
            float speed,
            DanmakuMessage message)
        {
            ItemId = itemId;
            TrackMode = trackMode;
            TrackIndex = trackIndex;
            StartX = startX;
            EndX = endX;
            CurrentX = currentX;
            Y = y;
            MeasuredWidth = measuredWidth;
            DurationSeconds = durationSeconds;
            Speed = speed;
            Message = message;
        }

        public int ItemId { get; }
        public DanmakuTrackMode TrackMode { get; }
        public int TrackIndex { get; }
        public float StartX { get; }
        public float EndX { get; }
        public float CurrentX { get; }
        public float Y { get; }
        public float MeasuredWidth { get; }
        public float DurationSeconds { get; }
        public float Speed { get; }
        public DanmakuMessage Message { get; }
    }

    /// <summary>Live position snapshot of an active scheduled danmaku item.</summary>
    public readonly struct DanmakuActiveItemState
    {
        public DanmakuActiveItemState(
            int itemId,
            DanmakuTrackMode trackMode,
            int trackIndex,
            float currentX,
            float y,
            float measuredWidth,
            float elapsedSeconds,
            float durationSeconds)
        {
            ItemId = itemId;
            TrackMode = trackMode;
            TrackIndex = trackIndex;
            CurrentX = currentX;
            Y = y;
            MeasuredWidth = measuredWidth;
            ElapsedSeconds = elapsedSeconds;
            DurationSeconds = durationSeconds;
        }

        public int ItemId { get; }
        public DanmakuTrackMode TrackMode { get; }
        public int TrackIndex { get; }
        public float CurrentX { get; }
        public float Y { get; }
        public float MeasuredWidth { get; }
        public float ElapsedSeconds { get; }
        public float DurationSeconds { get; }
    }
}
