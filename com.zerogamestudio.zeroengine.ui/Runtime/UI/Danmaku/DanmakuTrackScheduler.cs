using System;
using System.Collections.Generic;

namespace ZeroEngine.UI.Danmaku
{
    /// <summary>
    /// Engine-agnostic danmaku track scheduler supporting width-adaptive scroll durations, positive relative-velocity
    /// anti-catchup collision prevention, isolated TopFixed/BottomFixed/Scroll lanes, SafeArea/resize overflow track
    /// retirement, playback pause (<c>PlaybackSpeed == 0</c>), and bounded pending-queue expiration.
    /// Zero heap allocations occur during steady-state <see cref="Step"/> and <see cref="TrySubmit"/> calls.
    /// </summary>
    public sealed class DanmakuTrackScheduler
    {
        private struct ActiveItem
        {
            public int ItemId;
            public DanmakuTrackMode TrackMode;
            public int TrackIndex;
            public float StartX;
            public float EndX;
            public float CurrentX;
            public float Y;
            public float MeasuredWidth;
            public float DurationSeconds;
            public float Speed;
            public float ElapsedSeconds;
            public double SpawnedAtWallSeconds;
        }

        private struct TrackSlot
        {
            public int LastItemId;
            public double LastSpawnWallSeconds;
        }

        private struct PendingEntry
        {
            public DanmakuMessage Message;
            public float MeasuredWidth;
            public double EnqueuedAtWallSeconds;
        }

        private readonly DanmakuSettings settings;
        private readonly List<ActiveItem> activeItems;
        private readonly List<PendingEntry> pendingQueue;
        private TrackSlot[] scrollTracks;
        private TrackSlot[] topFixedTracks;
        private TrackSlot[] bottomFixedTracks;

        private float containerWidth;
        private float containerHeight;
        private float topInset;
        private float bottomInset;
        private float leftInset;
        private float rightInset;
        private float usableTopY;
        private float usableBottomY;
        private float fixedCenterX;
        private float scrollStartX;
        private float scrollBaseEndX;

        private int activeScrollTrackCount;
        private int activeTopFixedTrackCount;
        private int activeBottomFixedTrackCount;

        private int nextItemId = 1;
        private double wallClockSeconds;

        public DanmakuTrackScheduler(DanmakuSettings settings = null)
        {
            this.settings = settings != null ? settings.Clone() : new DanmakuSettings();
            this.settings.SanitizeInPlace();

            activeItems = new List<ActiveItem>(Math.Max(16, this.settings.MaxActiveItems));
            pendingQueue = new List<PendingEntry>(Math.Max(8, this.settings.MaxPendingQueue));
            scrollTracks = new TrackSlot[this.settings.MaxScrollTracks];
            topFixedTracks = new TrackSlot[this.settings.MaxTopFixedTracks];
            bottomFixedTracks = new TrackSlot[this.settings.MaxBottomFixedTracks];
            ResetTrackSlots();
        }

        public DanmakuSettings Settings => settings;
        public int ActiveCount => activeItems.Count;
        public int PendingCount => pendingQueue.Count;
        public int ActiveScrollTrackCount => activeScrollTrackCount;
        public int ActiveTopFixedTrackCount => activeTopFixedTrackCount;
        public int ActiveBottomFixedTrackCount => activeBottomFixedTrackCount;
        public float ScrollStartX => scrollStartX;
        public float ScrollBaseEndX => scrollBaseEndX;
        public double WallClockSeconds => wallClockSeconds;
        public int DroppedCount { get; private set; }
        public int ExpiredPendingCount { get; private set; }
        public int RejectedCount { get; private set; }

        /// <summary>Updates playback speed (0 pauses motion and queued spawns; negative/NaN clamps to 0).</summary>
        public void SetPlaybackSpeed(float speed)
        {
            settings.PlaybackSpeed = DanmakuSettings.IsFiniteNonNegative(speed) ? speed : 0f;
        }

        /// <summary>Applies updated settings safely and re-evaluates track capacities.</summary>
        public void ApplySettings(DanmakuSettings newSettings, List<int> retiredItemIds = null)
        {
            if (newSettings == null) return;
            settings.MaxScrollTracks = newSettings.MaxScrollTracks;
            settings.MaxTopFixedTracks = newSettings.MaxTopFixedTracks;
            settings.MaxBottomFixedTracks = newSettings.MaxBottomFixedTracks;
            settings.TrackHeight = newSettings.TrackHeight;
            settings.TopPadding = newSettings.TopPadding;
            settings.BottomPadding = newSettings.BottomPadding;
            settings.HorizontalSpawnMargin = newSettings.HorizontalSpawnMargin;
            settings.BaseScrollDurationSeconds = newSettings.BaseScrollDurationSeconds;
            settings.MinDurationMultiplier = newSettings.MinDurationMultiplier;
            settings.MaxDurationMultiplier = newSettings.MaxDurationMultiplier;
            settings.WidthForMaxDuration = newSettings.WidthForMaxDuration;
            settings.FixedDurationSeconds = newSettings.FixedDurationSeconds;
            settings.MinHorizontalGap = newSettings.MinHorizontalGap;
            settings.DefaultFontSize = newSettings.DefaultFontSize;
            settings.PlaybackSpeed = newSettings.PlaybackSpeed;
            settings.ClockMode = newSettings.ClockMode;
            settings.OverflowPolicy = newSettings.OverflowPolicy;
            settings.MaxPendingQueue = newSettings.MaxPendingQueue;
            settings.MaxPendingWaitSeconds = newSettings.MaxPendingWaitSeconds;
            settings.MaxActiveItems = newSettings.MaxActiveItems;
            settings.UseSafeArea = newSettings.UseSafeArea;
            settings.SanitizeInPlace();

            EnsureTrackArrays();
            TrimPendingQueueToBound();
            UpdateViewport(containerWidth, containerHeight, topInset, bottomInset, leftInset, rightInset, retiredItemIds);
        }

        /// <summary>
        /// Updates container dimensions and SafeArea insets. Any active item whose track falls outside the new
        /// fittable track count is immediately retired and its item ID appended to <paramref name="retiredItemIds"/>.
        /// </summary>
        public void UpdateViewport(
            float width,
            float height,
            float insetTop = 0f,
            float insetBottom = 0f,
            float insetLeft = 0f,
            float insetRight = 0f,
            List<int> retiredItemIds = null)
        {
            containerWidth = DanmakuSettings.IsFinitePositive(width) ? width : 0f;
            containerHeight = DanmakuSettings.IsFinitePositive(height) ? height : 0f;
            topInset = DanmakuSettings.IsFiniteNonNegative(insetTop) ? insetTop : 0f;
            bottomInset = DanmakuSettings.IsFiniteNonNegative(insetBottom) ? insetBottom : 0f;
            leftInset = DanmakuSettings.IsFiniteNonNegative(insetLeft) ? insetLeft : 0f;
            rightInset = DanmakuSettings.IsFiniteNonNegative(insetRight) ? insetRight : 0f;

            float usableWidth = containerWidth - leftInset - rightInset;
            float usableHeight = containerHeight - topInset - bottomInset - settings.TopPadding - settings.BottomPadding;

            if (usableWidth <= 0f || usableHeight <= 0f)
            {
                activeScrollTrackCount = 0;
                activeTopFixedTrackCount = 0;
                activeBottomFixedTrackCount = 0;
                usableTopY = 0f;
                usableBottomY = 0f;
                fixedCenterX = 0f;
                scrollStartX = 0f;
                scrollBaseEndX = 0f;
            }
            else
            {
                int maxFittableRows = (int)Math.Floor(usableHeight / settings.TrackHeight);
                if (maxFittableRows < 0) maxFittableRows = 0;

                // Partition maxFittableRows into strictly disjoint vertical bands:
                // reserve at least 1 row for Scroll when MaxScrollTracks > 0 so fixed lanes never starve scrolling.
                int remainingRows = maxFittableRows;
                int scrollReserve = settings.MaxScrollTracks > 0 && remainingRows > 0 ? 1 : 0;
                remainingRows -= scrollReserve;

                activeTopFixedTrackCount = Math.Min(settings.MaxTopFixedTracks, remainingRows);
                remainingRows -= activeTopFixedTrackCount;

                activeBottomFixedTrackCount = Math.Min(settings.MaxBottomFixedTracks, remainingRows);
                remainingRows -= activeBottomFixedTrackCount;

                activeScrollTrackCount = Math.Min(settings.MaxScrollTracks, scrollReserve + remainingRows);

                usableTopY = containerHeight * 0.5f - topInset - settings.TopPadding;
                usableBottomY = -containerHeight * 0.5f + bottomInset + settings.BottomPadding;
                fixedCenterX = (leftInset - rightInset) * 0.5f;
                scrollStartX = (containerWidth * 0.5f - rightInset) + settings.HorizontalSpawnMargin;
                scrollBaseEndX = (-containerWidth * 0.5f + leftInset) - settings.HorizontalSpawnMargin;
            }

            EnsureTrackArrays();
            RetireOverflowTracksAndRefreshY(retiredItemIds);
        }

        /// <summary>Computes the width-adaptive duration for a scrolling danmaku of <paramref name="measuredWidth"/>.</summary>
        public float ComputeScrollDuration(float measuredWidth, float durationOverrideSeconds = 0f)
        {
            if (DanmakuSettings.IsFinitePositive(durationOverrideSeconds))
                return Math.Max(0.05f, durationOverrideSeconds);

            float ratio = settings.WidthForMaxDuration > 0f
                ? Clamp01(measuredWidth / settings.WidthForMaxDuration)
                : 0.5f;
            float mult = settings.MinDurationMultiplier +
                         (settings.MaxDurationMultiplier - settings.MinDurationMultiplier) * ratio;
            float duration = settings.BaseScrollDurationSeconds * mult;
            return DanmakuSettings.IsFinitePositive(duration) ? Math.Max(0.05f, duration) : settings.BaseScrollDurationSeconds;
        }

        /// <summary>Computes the horizontal scroll speed (units/sec) for a scrolling danmaku of <paramref name="measuredWidth"/>.</summary>
        public float ComputeScrollSpeed(float measuredWidth, float durationSeconds)
        {
            if (!DanmakuSettings.IsFinitePositive(measuredWidth) || !DanmakuSettings.IsFinitePositive(durationSeconds))
                return 0f;
            float endX = scrollBaseEndX - measuredWidth;
            float travel = scrollStartX - endX;
            if (!DanmakuSettings.IsFinitePositive(travel))
                return 0f;
            float speed = travel / durationSeconds;
            return DanmakuSettings.IsFinitePositive(speed) ? speed : 0f;
        }

        /// <summary>
        /// Submits a danmaku message with its TMP-measured width.
        /// Returns <c>true</c> if admitted immediately onto a track (with <paramref name="placement"/> populated);
        /// returns <c>false</c> if queued, dropped, or rejected (invalid width/empty text).
        /// If fallback mode displaces an active fixed-track item, its ID is written to <paramref name="displacedItemId"/>.
        /// </summary>
        public bool TrySubmit(
            in DanmakuMessage message,
            float measuredWidth,
            out DanmakuPlacement placement,
            out bool queued,
            out int displacedItemId)
        {
            placement = default;
            queued = false;
            displacedItemId = 0;

            if (!message.HasText || !DanmakuSettings.IsFinitePositive(measuredWidth))
            {
                RejectedCount++;
                return false;
            }

            if (TryAdmitImmediate(in message, measuredWidth, out placement, out displacedItemId))
                return true;

            if (EnqueuePending(in message, measuredWidth))
            {
                queued = true;
                return false;
            }

            return false;
        }

        /// <summary>Convenience overload when caller does not need displacement tracking.</summary>
        public bool TrySubmit(
            in DanmakuMessage message,
            float measuredWidth,
            out DanmakuPlacement placement,
            out bool queued)
        {
            return TrySubmit(in message, measuredWidth, out placement, out queued, out _);
        }

        /// <summary>
        /// Advances wall clock, expires timed-out pending items, advances active items by <c>dt * PlaybackSpeed</c>,
        /// removes completed items, and drains newly admitable pending items.
        /// </summary>
        public void Step(
            float rawDeltaTime,
            List<int> completedItemIds,
            List<DanmakuPlacement> spawnedPlacements)
        {
            float safeDelta = DanmakuSettings.IsFiniteNonNegative(rawDeltaTime) ? rawDeltaTime : 0f;
            wallClockSeconds += safeDelta;

            ExpirePendingEntries();

            float speedScale = DanmakuSettings.IsFiniteNonNegative(settings.PlaybackSpeed) ? settings.PlaybackSpeed : 0f;
            float playbackDt = safeDelta * speedScale;

            if (playbackDt > 0f)
            {
                for (int i = activeItems.Count - 1; i >= 0; i--)
                {
                    ActiveItem item = activeItems[i];
                    item.ElapsedSeconds += playbackDt;
                    bool completed;
                    if (item.TrackMode == DanmakuTrackMode.ScrollRightToLeft)
                    {
                        item.CurrentX -= item.Speed * playbackDt;
                        completed = item.CurrentX <= item.EndX || item.ElapsedSeconds >= item.DurationSeconds;
                    }
                    else
                    {
                        completed = item.ElapsedSeconds >= item.DurationSeconds;
                    }

                    if (completed)
                    {
                        ClearTrackOccupancyIfMatches(item.TrackMode, item.TrackIndex, item.ItemId);
                        activeItems.RemoveAt(i);
                        completedItemIds?.Add(item.ItemId);
                    }
                    else
                    {
                        activeItems[i] = item;
                    }
                }
            }

            if (speedScale > 0f && pendingQueue.Count > 0 && activeItems.Count < settings.MaxActiveItems)
            {
                DrainPendingQueue(completedItemIds, spawnedPlacements);
            }
        }

        /// <summary>Copies current active item coordinates into <paramref name="destination"/> without allocating.</summary>
        public void CopyActiveStates(List<DanmakuActiveItemState> destination)
        {
            if (destination == null) return;
            destination.Clear();
            for (int i = 0; i < activeItems.Count; i++)
            {
                ActiveItem item = activeItems[i];
                destination.Add(new DanmakuActiveItemState(
                    item.ItemId,
                    item.TrackMode,
                    item.TrackIndex,
                    item.CurrentX,
                    item.Y,
                    item.MeasuredWidth,
                    item.ElapsedSeconds,
                    item.DurationSeconds));
            }
        }

        /// <summary>Returns the current active item count snapshot by index without allocating.</summary>
        public DanmakuActiveItemState GetActiveStateAt(int index)
        {
            ActiveItem item = activeItems[index];
            return new DanmakuActiveItemState(
                item.ItemId,
                item.TrackMode,
                item.TrackIndex,
                item.CurrentX,
                item.Y,
                item.MeasuredWidth,
                item.ElapsedSeconds,
                item.DurationSeconds);
        }

        /// <summary>Clears all active items, track slots, and pending entries.</summary>
        public void ClearAll(List<int> clearedItemIds = null)
        {
            if (clearedItemIds != null)
            {
                for (int i = 0; i < activeItems.Count; i++)
                    clearedItemIds.Add(activeItems[i].ItemId);
            }

            activeItems.Clear();
            pendingQueue.Clear();
            ResetTrackSlots();
        }

        private bool TryAdmitImmediate(
            in DanmakuMessage message,
            float measuredWidth,
            out DanmakuPlacement placement,
            out int displacedItemId)
        {
            placement = default;
            displacedItemId = 0;

            float speedScale = DanmakuSettings.IsFiniteNonNegative(settings.PlaybackSpeed) ? settings.PlaybackSpeed : 0f;
            if (speedScale <= 0f)
                return false;

            if (activeItems.Count >= settings.MaxActiveItems)
                return false;

            int trackCount = GetTrackCountForMode(message.TrackMode);
            if (trackCount <= 0)
                return false;

            if (message.TrackMode == DanmakuTrackMode.ScrollRightToLeft)
            {
                float duration = ComputeScrollDuration(measuredWidth, message.DurationOverrideSeconds);
                float speed = ComputeScrollSpeed(measuredWidth, duration);
                if (!DanmakuSettings.IsFinitePositive(speed) || !DanmakuSettings.IsFinitePositive(duration))
                {
                    RejectedCount++;
                    return false;
                }

                int trackIndex = FindScrollTrack(speed);
                if (trackIndex < 0)
                    return false;

                float endX = scrollBaseEndX - measuredWidth;
                float y = ComputeTrackY(DanmakuTrackMode.ScrollRightToLeft, trackIndex);
                int id = nextItemId++;

                activeItems.Add(new ActiveItem
                {
                    ItemId = id,
                    TrackMode = DanmakuTrackMode.ScrollRightToLeft,
                    TrackIndex = trackIndex,
                    StartX = scrollStartX,
                    EndX = endX,
                    CurrentX = scrollStartX,
                    Y = y,
                    MeasuredWidth = measuredWidth,
                    DurationSeconds = duration,
                    Speed = speed,
                    ElapsedSeconds = 0f,
                    SpawnedAtWallSeconds = wallClockSeconds
                });

                scrollTracks[trackIndex].LastItemId = id;
                scrollTracks[trackIndex].LastSpawnWallSeconds = wallClockSeconds;

                placement = new DanmakuPlacement(
                    id,
                    DanmakuTrackMode.ScrollRightToLeft,
                    trackIndex,
                    scrollStartX,
                    endX,
                    scrollStartX,
                    y,
                    measuredWidth,
                    duration,
                    speed,
                    message);
                return true;
            }
            else
            {
                float duration = DanmakuSettings.IsFinitePositive(message.DurationOverrideSeconds)
                    ? Math.Max(0.05f, message.DurationOverrideSeconds)
                    : settings.FixedDurationSeconds;
                if (!DanmakuSettings.IsFinitePositive(duration))
                {
                    RejectedCount++;
                    return false;
                }

                TrackSlot[] slots = GetSlotsForMode(message.TrackMode);
                int trackIndex = FindFixedTrack(slots, trackCount, out int existingItemId);
                if (trackIndex < 0)
                    return false;

                if (existingItemId != 0)
                {
                    RemoveActiveItemById(existingItemId);
                    displacedItemId = existingItemId;
                }

                float y = ComputeTrackY(message.TrackMode, trackIndex);
                int id = nextItemId++;

                activeItems.Add(new ActiveItem
                {
                    ItemId = id,
                    TrackMode = message.TrackMode,
                    TrackIndex = trackIndex,
                    StartX = fixedCenterX,
                    EndX = fixedCenterX,
                    CurrentX = fixedCenterX,
                    Y = y,
                    MeasuredWidth = measuredWidth,
                    DurationSeconds = duration,
                    Speed = 0f,
                    ElapsedSeconds = 0f,
                    SpawnedAtWallSeconds = wallClockSeconds
                });

                slots[trackIndex].LastItemId = id;
                slots[trackIndex].LastSpawnWallSeconds = wallClockSeconds;

                placement = new DanmakuPlacement(
                    id,
                    message.TrackMode,
                    trackIndex,
                    fixedCenterX,
                    fixedCenterX,
                    fixedCenterX,
                    y,
                    measuredWidth,
                    duration,
                    0f,
                    message);
                return true;
            }
        }

        private int FindScrollTrack(float newSpeed)
        {
            int fallbackTrack = -1;
            double oldestSpawnTime = double.MaxValue;

            for (int i = 0; i < activeScrollTrackCount; i++)
            {
                int lastId = scrollTracks[i].LastItemId;
                if (lastId == 0 || !TryGetActiveItem(lastId, out ActiveItem prev))
                    return i;

                if (IsScrollTrackSafe(in prev, newSpeed))
                    return i;

                if (scrollTracks[i].LastSpawnWallSeconds < oldestSpawnTime)
                {
                    oldestSpawnTime = scrollTracks[i].LastSpawnWallSeconds;
                    fallbackTrack = i;
                }
            }

            if (settings.OverflowPolicy == DanmakuOverflowPolicy.FallbackOldestTrack)
                return fallbackTrack;

            return -1;
        }

        /// <summary>
        /// Anti-catchup physical safety criterion:
        /// <c>gapDistance - max(0, v_new - v_prev) * (remainingDist_prev / v_prev) >= minGap</c>.
        /// </summary>
        private bool IsScrollTrackSafe(in ActiveItem prev, float newSpeed)
        {
            if (!DanmakuSettings.IsFinitePositive(prev.Speed) || !DanmakuSettings.IsFinitePositive(newSpeed))
                return false;

            float prevTailX = prev.CurrentX + prev.MeasuredWidth;
            float gapDistance = scrollStartX - prevTailX;
            if (gapDistance < settings.MinHorizontalGap)
                return false;

            float relativeSpeed = newSpeed - prev.Speed;
            if (relativeSpeed <= 0f)
                return true;

            float remainingDistPrev = prev.CurrentX - prev.EndX;
            if (remainingDistPrev <= 0f)
                return true;

            float remainingTimePrev = remainingDistPrev / prev.Speed;
            float closingDistance = relativeSpeed * remainingTimePrev;
            return (gapDistance - closingDistance) >= settings.MinHorizontalGap;
        }

        private int FindFixedTrack(TrackSlot[] slots, int trackCount, out int displacedItemId)
        {
            displacedItemId = 0;
            int oldestTrack = -1;
            int oldestItemId = 0;
            double oldestSpawn = double.MaxValue;

            for (int i = 0; i < trackCount; i++)
            {
                int lastId = slots[i].LastItemId;
                if (lastId == 0 || !TryGetActiveItem(lastId, out _))
                    return i;

                if (slots[i].LastSpawnWallSeconds < oldestSpawn)
                {
                    oldestSpawn = slots[i].LastSpawnWallSeconds;
                    oldestTrack = i;
                    oldestItemId = lastId;
                }
            }

            if (settings.OverflowPolicy == DanmakuOverflowPolicy.FallbackOldestTrack && oldestTrack >= 0)
            {
                displacedItemId = oldestItemId;
                return oldestTrack;
            }

            return -1;
        }

        private bool EnqueuePending(in DanmakuMessage message, float measuredWidth)
        {
            if (settings.MaxPendingQueue <= 0)
            {
                DroppedCount++;
                return false;
            }

            while (pendingQueue.Count >= settings.MaxPendingQueue)
            {
                pendingQueue.RemoveAt(0);
                DroppedCount++;
            }

            pendingQueue.Add(new PendingEntry
            {
                Message = message,
                MeasuredWidth = measuredWidth,
                EnqueuedAtWallSeconds = wallClockSeconds
            });
            return true;
        }

        private void ExpirePendingEntries()
        {
            if (pendingQueue.Count == 0)
                return;

            float maxWait = settings.MaxPendingWaitSeconds;
            for (int i = pendingQueue.Count - 1; i >= 0; i--)
            {
                double waited = wallClockSeconds - pendingQueue[i].EnqueuedAtWallSeconds;
                if (waited > maxWait)
                {
                    pendingQueue.RemoveAt(i);
                    ExpiredPendingCount++;
                }
            }
        }

        private void DrainPendingQueue(List<int> displacedItemIds, List<DanmakuPlacement> spawnedPlacements)
        {
            int i = 0;
            while (i < pendingQueue.Count && activeItems.Count < settings.MaxActiveItems)
            {
                PendingEntry entry = pendingQueue[i];
                if (TryAdmitImmediate(in entry.Message, entry.MeasuredWidth, out DanmakuPlacement placement, out int displacedId))
                {
                    pendingQueue.RemoveAt(i);
                    if (displacedId != 0)
                        displacedItemIds?.Add(displacedId);
                    spawnedPlacements?.Add(placement);
                }
                else
                {
                    i++;
                }
            }
        }

        private void RetireOverflowTracksAndRefreshY(List<int> retiredItemIds)
        {
            for (int i = activeItems.Count - 1; i >= 0; i--)
            {
                ActiveItem item = activeItems[i];
                int limit = GetTrackCountForMode(item.TrackMode);
                if (item.TrackIndex >= limit)
                {
                    ClearTrackOccupancyIfMatches(item.TrackMode, item.TrackIndex, item.ItemId);
                    activeItems.RemoveAt(i);
                    retiredItemIds?.Add(item.ItemId);
                }
                else
                {
                    item.Y = ComputeTrackY(item.TrackMode, item.TrackIndex);
                    if (item.TrackMode == DanmakuTrackMode.ScrollRightToLeft)
                    {
                        float newEndX = scrollBaseEndX - item.MeasuredWidth;
                        if (newEndX < item.EndX && DanmakuSettings.IsFinitePositive(item.Speed))
                        {
                            float extraDistance = item.EndX - newEndX;
                            item.EndX = newEndX;
                            item.DurationSeconds += extraDistance / item.Speed;
                        }
                    }
                    else
                    {
                        item.CurrentX = fixedCenterX;
                    }
                    activeItems[i] = item;
                }
            }

            ClearSlotsFrom(scrollTracks, activeScrollTrackCount);
            ClearSlotsFrom(topFixedTracks, activeTopFixedTrackCount);
            ClearSlotsFrom(bottomFixedTracks, activeBottomFixedTrackCount);
        }

        private float ComputeTrackY(DanmakuTrackMode mode, int trackIndex)
        {
            float halfTrack = settings.TrackHeight * 0.5f;
            if (mode == DanmakuTrackMode.BottomFixed)
                return usableBottomY + halfTrack + trackIndex * settings.TrackHeight;
            if (mode == DanmakuTrackMode.TopFixed)
                return usableTopY - halfTrack - trackIndex * settings.TrackHeight;
            return usableTopY - halfTrack - (activeTopFixedTrackCount + trackIndex) * settings.TrackHeight;
        }

        private int GetTrackCountForMode(DanmakuTrackMode mode)
        {
            switch (mode)
            {
                case DanmakuTrackMode.TopFixed:
                    return activeTopFixedTrackCount;
                case DanmakuTrackMode.BottomFixed:
                    return activeBottomFixedTrackCount;
                default:
                    return activeScrollTrackCount;
            }
        }

        private TrackSlot[] GetSlotsForMode(DanmakuTrackMode mode)
        {
            switch (mode)
            {
                case DanmakuTrackMode.TopFixed:
                    return topFixedTracks;
                case DanmakuTrackMode.BottomFixed:
                    return bottomFixedTracks;
                default:
                    return scrollTracks;
            }
        }

        private bool TryGetActiveItem(int itemId, out ActiveItem found)
        {
            for (int i = 0; i < activeItems.Count; i++)
            {
                if (activeItems[i].ItemId == itemId)
                {
                    found = activeItems[i];
                    return true;
                }
            }

            found = default;
            return false;
        }

        private void RemoveActiveItemById(int itemId)
        {
            for (int i = activeItems.Count - 1; i >= 0; i--)
            {
                if (activeItems[i].ItemId == itemId)
                {
                    ActiveItem item = activeItems[i];
                    ClearTrackOccupancyIfMatches(item.TrackMode, item.TrackIndex, item.ItemId);
                    activeItems.RemoveAt(i);
                    return;
                }
            }
        }

        private void ClearTrackOccupancyIfMatches(DanmakuTrackMode mode, int trackIndex, int itemId)
        {
            TrackSlot[] slots = GetSlotsForMode(mode);
            if (trackIndex >= 0 && trackIndex < slots.Length && slots[trackIndex].LastItemId == itemId)
                slots[trackIndex].LastItemId = 0;
        }

        private void EnsureTrackArrays()
        {
            if (scrollTracks.Length != settings.MaxScrollTracks)
                ResizeSlotArray(ref scrollTracks, settings.MaxScrollTracks);
            if (topFixedTracks.Length != settings.MaxTopFixedTracks)
                ResizeSlotArray(ref topFixedTracks, settings.MaxTopFixedTracks);
            if (bottomFixedTracks.Length != settings.MaxBottomFixedTracks)
                ResizeSlotArray(ref bottomFixedTracks, settings.MaxBottomFixedTracks);
        }

        private static void ResizeSlotArray(ref TrackSlot[] array, int newLength)
        {
            var next = new TrackSlot[Math.Max(0, newLength)];
            int copy = Math.Min(array.Length, next.Length);
            for (int i = 0; i < copy; i++)
                next[i] = array[i];
            array = next;
        }

        private void TrimPendingQueueToBound()
        {
            while (pendingQueue.Count > settings.MaxPendingQueue)
            {
                pendingQueue.RemoveAt(0);
                DroppedCount++;
            }
        }

        private void ResetTrackSlots()
        {
            ClearSlotsFrom(scrollTracks, 0);
            ClearSlotsFrom(topFixedTracks, 0);
            ClearSlotsFrom(bottomFixedTracks, 0);
        }

        private static void ClearSlotsFrom(TrackSlot[] slots, int startIndex)
        {
            if (slots == null) return;
            for (int i = Math.Max(0, startIndex); i < slots.Length; i++)
                slots[i] = default;
        }

        private static float Clamp01(float value)
        {
            if (value <= 0f) return 0f;
            if (value >= 1f) return 1f;
            return value;
        }
    }
}
