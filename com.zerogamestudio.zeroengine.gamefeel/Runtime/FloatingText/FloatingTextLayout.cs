using System;
using System.Collections.Generic;

namespace ZeroEngine.GameFeel
{
    /// <summary>Caller-owned tuning for <see cref="FloatingTextLayout"/>. Pixel values refer to a 1080p reference.</summary>
    [Serializable]
    public sealed class FloatingTextLayoutSettings
    {
        /// <summary>Fountain lets displays fan horizontally with fixed birth sides; VerticalStack keeps a clean column.</summary>
        public FloatingTextLayoutMode Mode = FloatingTextLayoutMode.Fountain;
        /// <summary>Readable displays kept per stacking group; older ordinary displays beyond this retire early.</summary>
        public int MaxPerGroup = 6;
        /// <summary>Preferred gap between stacked displays (1080p pixels).</summary>
        public float SpacingPixels = 5f;
        /// <summary>Minimum gap used when a group becomes dense (1080p pixels, never overlaps glyph bodies).</summary>
        public float MinSpacingPixels = 2f;
        /// <summary>Extra vertical clearance around higher-priority displays (for example criticals, 1080p pixels).</summary>
        public float PrioritySpacingPixels = 8f;
        /// <summary>Gap kept between different stacking groups (1080p pixels).</summary>
        public float GroupPaddingPixels = 10f;
        /// <summary>Maximum extra outward horizontal nudge along a display's own birth side in Fountain mode (1080p px).</summary>
        public float MaxSideNudgePixels = 64f;
        /// <summary>Minimum clearance kept above the target's anchor floor when HasFloor is set (1080p pixels).</summary>
        public float TargetHeadPaddingPixels = 12f;
        /// <summary>Minimum age before an ordinary display may be retired to make room.</summary>
        public float MinReadableSeconds = .2f;
        /// <summary>When protected displays alone exceed MaxPerGroup (e.g. 100% crit builds), retire the oldest protected displays past MaxPerGroup after ordinary ones.</summary>
        public bool CapProtectedOverflow = true;
        /// <summary>Lightweight hero-protecting anti-overlap assist in Scatter mode (locks offset at birth/size change).</summary>
        public bool ScatterAssist;
        /// <summary>Preferred pixel clearance between displays in ScatterAssist mode (1080p reference).</summary>
        public float ScatterGapPixels = 6f;
        /// <summary>Maximum horizontal nudge in ScatterAssist mode (1080p reference).</summary>
        public float ScatterMaxHorizontalNudgePixels = 48f;
        /// <summary>Coarse grid size metadata in 1080p pixels for ScatterAssist.</summary>
        public float ScatterGridPixels = 8f;
        /// <summary>Maximum candidate slots evaluated per newly placed display in ScatterAssist mode.</summary>
        public int ScatterCandidateCount = 12;
        /// <summary>Visible non-leaving damage display count where crowd density starts ramping from 0.</summary>
        public int CrowdStart = 30;
        /// <summary>Visible non-leaving damage display count where crowd density reaches 1.</summary>
        public int CrowdFull = 60;
        /// <summary>Duration in seconds a target group holds its promoted hero focus before rotating.</summary>
        public float FocusHoldSeconds = .22f;
        /// <summary>Hero focus hold duration when screen crowd density reaches CrowdFull (keeps 1 crisp crown per target).</summary>
        public float FocusHoldCrowdSeconds = .52f;
        /// <summary>Resolve overlaps between neighbouring groups after each group is stacked and clamped.</summary>
        public bool ResolveAcrossGroups = true;
        /// <summary>Keep groups inside the safe rectangle by translating the whole group.</summary>
        public bool ClampToScreen = true;

        public FloatingTextLayoutSettings Clone() => (FloatingTextLayoutSettings)MemberwiseClone();
    }

    /// <summary>One display participating in a layout pass. Inputs are filled by the caller; outputs by Solve.</summary>
    public struct FloatingTextLayoutItem
    {
        public ulong Group;
        public int Priority;
        public bool Protected;
        /// <summary>True when this display is the hero/primary focus of its group.</summary>
        public bool IsFocus;
        /// <summary>Monotonic creation order; larger is newer.</summary>
        public long Order;
        /// <summary>Fixed horizontal spray side (-1 left, +1 right) assigned at birth; 0 treated as +1.</summary>
        public int SideSign;
        public double Age;
        /// <summary>Optional effective readable age since spawn or last merge flush (<=0 falls back to Age).</summary>
        public double ReadableAge;
        public bool Leaving;
        /// <summary>Optional minimum bottom screen Y (e.g. target head line).</summary>
        public float FloorY;
        public bool HasFloor;
        /// <summary>Natural (unplaced) screen rectangle.</summary>
        public FloatingTextRect Bounds;
        /// <summary>Content revision from the renderer; ScatterAssist only re-solves on birth or content width change.</summary>
        public uint ContentVersion;
        /// <summary>Caller-persisted ScatterAssist lock preventing frame-to-frame slot jumping.</summary>
        public bool HasLockedOffset;
        public uint LockedContentVersion;
        public float LockedOffsetX, LockedOffsetY;

        public float OffsetX, OffsetY;
        public bool RetireRequested;
    }

    /// <summary>
    /// Deterministic screen-space layout for floating text: fixed-order monotone collision solver (guaranteed zero
    /// intra-group overlap), priority-first focal placement, fixed-side Fountain outward nudge (never flips across
    /// centre), target head-floor protection, whole-group screen clamping, exact rect-level cross-group separation
    /// and early retirement of the oldest ordinary displays. Allocation-free after warm-up.
    /// </summary>
    public sealed class FloatingTextLayout
    {
        private readonly FloatingTextLayoutSettings settings;
        private FloatingTextLayoutItem[] items = Array.Empty<FloatingTextLayoutItem>();
        private int[] order = Array.Empty<int>();
        private int[] scatterOrder = Array.Empty<int>();
        private FloatingTextRect[] placed = new FloatingTextRect[64];
        private int[] placedPriorities = new int[64];
        private bool[] placedFocus = new bool[64];
        private GroupSpan[] groups = new GroupSpan[16];
        private int[] groupOrder = new int[16];
        private readonly ItemComparer itemComparer;
        private readonly ScatterPriorityComparer scatterComparer;
        private readonly GroupComparer groupComparer;

        private struct GroupSpan
        {
            public int Start, Count, PlacedStart, PlacedCount, Priority;
            public long Oldest;
            public ulong Id;
            public FloatingTextRect ClampUnion, FullUnion;
            public float MinFloorY;
            public bool HasFloor;
            public float Dx, Dy;
        }

        public FloatingTextLayout(FloatingTextLayoutSettings settings = null)
        {
            this.settings = settings ?? new FloatingTextLayoutSettings();
            itemComparer = new ItemComparer(this);
            scatterComparer = new ScatterPriorityComparer(this);
            groupComparer = new GroupComparer(this);
        }

        public FloatingTextLayoutSettings Settings => settings;

        /// <summary>Solves offsets in place for the first <paramref name="count"/> items.</summary>
        public void Solve(FloatingTextLayoutItem[] input, int count, in FloatingTextScreen screen)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            if (count < 0 || count > input.Length) throw new ArgumentOutOfRangeException(nameof(count));
            items = input;
            for (int i = 0; i < count; i++) { items[i].OffsetX = items[i].OffsetY = 0f; items[i].RetireRequested = false; }
            if (count == 0) return;

            if (order.Length < count) order = new int[Math.Max(count, order.Length * 2)];
            for (int i = 0; i < count; i++) order[i] = i;
            Sort(order, count, itemComparer);

            if (settings.Mode == FloatingTextLayoutMode.Scatter)
            {
                SolveScatter(count, screen);
                return;
            }

            float scale = screen.PixelScale;
            float spacing = Math.Max(0f, settings.SpacingPixels) * scale;
            float minSpacing = Math.Min(spacing, Math.Max(0f, settings.MinSpacingPixels) * scale);
            float prioritySpacing = Math.Max(spacing, settings.PrioritySpacingPixels * scale);
            float padding = Math.Max(0f, settings.GroupPaddingPixels) * scale;
            float maxSideNudge = settings.Mode == FloatingTextLayoutMode.Fountain
                ? Math.Max(0f, settings.MaxSideNudgePixels) * scale : 0f;
            float headPad = Math.Max(0f, settings.TargetHeadPaddingPixels) * scale;

            int groupCount = 0;
            int totalPlaced = 0;
            for (int start = 0; start < count;)
            {
                int first = order[start];
                ulong id = items[first].Group;
                int end = start + 1;
                if (id != 0)
                    while (end < count && items[order[end]].Group == id) end++;
                EnsureGroupCapacity(groupCount + 1);
                EnsurePlacedCapacity(totalPlaced + (end - start));
                var span = SolveGroup(start, end - start, totalPlaced, id, spacing, minSpacing, prioritySpacing,
                    maxSideNudge, headPad, screen.Safe);
                totalPlaced += span.PlacedCount;
                groups[groupCount++] = span;
                start = end;
            }

            for (int g = 0; g < groupCount; g++) groupOrder[g] = g;
            Sort(groupOrder, groupCount, groupComparer);

            for (int k = 0; k < groupCount; k++)
            {
                int gi = groupOrder[k];
                ref var group = ref groups[gi];
                float dx = 0f, dy = 0f;
                if (settings.ClampToScreen) Clamp(group.ClampUnion, screen.Safe, group.HasFloor, group.MinFloorY, ref dx, ref dy);
                if (settings.ResolveAcrossGroups && k > 0)
                    Separate(gi, k, padding, screen.Safe, ref dx, ref dy);
                group.Dx = dx; group.Dy = dy;
            }

            for (int g = 0; g < groupCount; g++)
            {
                var group = groups[g];
                if (group.Dx == 0f && group.Dy == 0f) continue;
                for (int i = 0; i < group.Count; i++)
                {
                    ref var item = ref items[order[group.Start + i]];
                    item.OffsetX += group.Dx; item.OffsetY += group.Dy;
                }
            }
        }

        private void SolveScatter(int count, in FloatingTextScreen screen)
        {
            var safe = screen.Safe;
            for (int start = 0; start < count;)
            {
                int first = order[start];
                ulong id = items[first].Group;
                int end = start + 1;
                if (id != 0)
                    while (end < count && items[order[end]].Group == id) end++;
                RetireOverflow(start, end - start);
                start = end;
            }

            if (!settings.ScatterAssist)
            {
                if (settings.ClampToScreen && !safe.IsEmpty)
                {
                    for (int i = 0; i < count; i++)
                    {
                        ref var item = ref items[order[i]];
                        if (item.Bounds.IsEmpty) continue;
                        float dx = 0f, dy = 0f;
                        Clamp(item.Bounds, safe, false, 0f, ref dx, ref dy);
                        item.OffsetX = dx;
                        item.OffsetY = dy;
                    }
                }
                return;
            }

            // ScatterAssist: Hero Focus displays claim space first, locked offsets never jump frame-to-frame,
            // and new arrivals probe up to ScatterCandidateCount bounded slots around their natural trajectory.
            if (scatterOrder.Length < count) scatterOrder = new int[Math.Max(count, scatterOrder.Length * 2)];
            for (int i = 0; i < count; i++) scatterOrder[i] = i;
            Sort(scatterOrder, count, scatterComparer);
            EnsurePlacedCapacity(count);

            float scale = screen.PixelScale;
            float gap = Math.Max(0f, settings.ScatterGapPixels) * scale;
            float maxHoriz = Math.Max(0f, settings.ScatterMaxHorizontalNudgePixels) * scale;
            float headPad = Math.Max(0f, settings.TargetHeadPaddingPixels) * scale;
            int maxCandidates = Math.Max(1, settings.ScatterCandidateCount);

            int placedCount = 0;
            for (int k = 0; k < count; k++)
            {
                ref var item = ref items[scatterOrder[k]];
                var rect = item.Bounds;
                if (rect.IsEmpty) continue;

                float floorLine = item.HasFloor ? item.FloorY + headPad : 0f;
                float floorDy = item.HasFloor ? Math.Max(0f, floorLine - rect.YMin) : 0f;

                float chosenDx, chosenDy;
                if (item.HasLockedOffset && item.LockedContentVersion == item.ContentVersion)
                {
                    chosenDx = item.LockedOffsetX;
                    chosenDy = Math.Max(item.LockedOffsetY, floorDy);
                    if (settings.ClampToScreen && !safe.IsEmpty)
                    {
                        float cdx = 0f, cdy = 0f;
                        Clamp(rect.Offset(chosenDx, chosenDy), safe, item.HasFloor, floorLine, ref cdx, ref cdy);
                        chosenDx += cdx;
                        chosenDy += cdy;
                    }
                }
                else
                {
                    // Strictly bound outermost 1.45x horizontal fan slot inside maxHoriz so adjacent targets never bleed.
                    float stepX = Math.Min(maxHoriz / 1.45f, rect.Width * .5f);
                    float stepY = rect.Height + gap;
                    float side = item.SideSign < 0 ? -1f : 1f;
                    float bestDx = 0f, bestDy = floorDy, bestCost = float.MaxValue;
                    int evaluated = 0;

                    // Keep ScatterAssist compact and grounded: max 2 vertical tiers with gentle horizontal fanning first.
                    for (int row = 0; row < 3 && evaluated < maxCandidates; row++)
                    {
                        for (int col = 0; col < 4 && evaluated < maxCandidates; col++, evaluated++)
                        {
                            float candDx = col switch
                            {
                                1 => side * stepX,
                                2 => -side * stepX,
                                3 => side * stepX * 1.45f,
                                _ => 0f,
                            };
                            float candDy = floorDy + row * stepY;
                            var shifted = rect.Offset(candDx, candDy);
                            if (settings.ClampToScreen && !safe.IsEmpty)
                            {
                                float cdx = 0f, cdy = 0f;
                                Clamp(shifted, safe, item.HasFloor, floorLine, ref cdx, ref cdy);
                                candDx += cdx;
                                candDy += cdy;
                                shifted = rect.Offset(candDx, candDy);
                            }

                            float overlapCost = 0f;
                            for (int p = 0; p < placedCount; p++)
                            {
                                var other = placed[p];
                                float ox = Math.Min(shifted.XMax + gap, other.XMax) - Math.Max(shifted.XMin - gap, other.XMin);
                                if (ox <= 0f) continue;
                                float oy = Math.Min(shifted.YMax + gap, other.YMax) - Math.Max(shifted.YMin - gap, other.YMin);
                                if (oy <= 0f) continue;
                                float area = ox * oy;
                                overlapCost += placedFocus[p] ? area * 100f : area;
                            }

                            float distPenalty = Math.Abs(candDx) * .08f + Math.Abs(candDy - floorDy) * .16f;
                            float totalCost = overlapCost + distPenalty;
                            if (totalCost < bestCost)
                            {
                                bestCost = totalCost;
                                bestDx = candDx;
                                bestDy = candDy;
                                if (overlapCost <= 0f && row == 0 && col == 0)
                                {
                                    evaluated = maxCandidates;
                                    break;
                                }
                            }
                        }
                    }

                    chosenDx = bestDx;
                    chosenDy = bestDy;
                    item.LockedOffsetX = chosenDx;
                    item.LockedOffsetY = chosenDy;
                    item.LockedContentVersion = item.ContentVersion;
                    item.HasLockedOffset = true;
                }

                item.OffsetX = chosenDx;
                item.OffsetY = chosenDy;
                if (!item.Leaving && !item.RetireRequested)
                {
                    placed[placedCount] = rect.Offset(chosenDx, chosenDy);
                    placedFocus[placedCount] = item.IsFocus;
                    placedCount++;
                }
            }
        }

        private GroupSpan SolveGroup(int start, int count, int placedStart, ulong id,
            float spacing, float minSpacing, float prioritySpacing, float maxSideNudge, float headPad,
            in FloatingTextRect safe)
        {
            var span = new GroupSpan
            {
                Start = start, Count = count, PlacedStart = placedStart, PlacedCount = 0,
                Id = id, Oldest = long.MaxValue, Priority = int.MinValue
            };
            RetireOverflow(start, count);

            // Compress spacing gracefully when a group is crowded, while keeping digit bodies strictly overlap-free.
            int liveCount = 0;
            for (int i = 0; i < count; i++) if (!items[order[start + i]].Leaving) liveCount++;
            float effectiveSpacing = liveCount > settings.MaxPerGroup ? minSpacing : spacing;
            float effectivePrioritySpacing = liveCount > settings.MaxPerGroup
                ? Math.Max(minSpacing, prioritySpacing * .65f) : prioritySpacing;

            int placedCount = 0;
            FloatingTextRect allUnion = default;
            for (int i = 0; i < count; i++)
            {
                ref var item = ref items[order[start + i]];
                if (item.Order < span.Oldest) span.Oldest = item.Order;
                if (item.Priority > span.Priority) span.Priority = item.Priority;
                var rect = item.Bounds;
                if (rect.IsEmpty) continue;

                float floorDy = item.HasFloor ? Math.Max(0f, (item.FloorY + headPad) - rect.YMin) : 0f;
                float bestDx = 0f;
                float bestDy = SolveUpward(rect, 0f, floorDy, placedStart, placedCount,
                    item.Priority, effectiveSpacing, effectivePrioritySpacing);

                // In Fountain mode, ordinary items pushed up significantly may nudge outward along their OWN fixed
                // birth side (never flipping across centre) if that meaningfully lowers vertical climb within safe X.
                if (maxSideNudge > 0f && item.Priority <= 0 && !item.Leaving && bestDy > floorDy + 1f && placedCount > 0)
                {
                    int side = item.SideSign < 0 ? -1 : 1;
                    float nudge = ComputeSideNudge(rect, side, floorDy, maxSideNudge, placedStart, placedCount,
                        effectiveSpacing, safe);
                    if (nudge != 0f)
                    {
                        float nudgedDy = SolveUpward(rect, nudge, floorDy, placedStart, placedCount,
                            item.Priority, effectiveSpacing, effectivePrioritySpacing);
                        // Accept the same-side outward nudge only when it noticeably reduces upward climb.
                        if (nudgedDy + rect.Height * .45f < bestDy)
                        {
                            bestDx = nudge;
                            bestDy = nudgedDy;
                        }
                    }
                }

                item.OffsetX = bestDx;
                item.OffsetY = bestDy;
                var finalRect = rect.Offset(bestDx, bestDy);
                if (i > 0 && settings.ClampToScreen && !safe.IsEmpty && finalRect.YMax > safe.YMax &&
                    !item.Leaving && !item.Protected && item.Age >= settings.MinReadableSeconds)
                {
                    item.RetireRequested = true;
                }
                placed[placedStart + placedCount] = finalRect;
                placedPriorities[placedStart + placedCount] = item.Priority;
                placedCount++;
                allUnion = FloatingTextRect.Union(allUnion, finalRect);
                // Leaving/retiring ghosts at the top must not drag live displays down onto the target body.
                if (!item.Leaving && !item.RetireRequested)
                {
                    span.ClampUnion = FloatingTextRect.Union(span.ClampUnion, finalRect);
                    if (item.HasFloor)
                    {
                        float floorLine = item.FloorY + headPad;
                        span.MinFloorY = span.HasFloor ? Math.Min(span.MinFloorY, floorLine) : floorLine;
                        span.HasFloor = true;
                    }
                }
            }
            if (span.ClampUnion.IsEmpty) span.ClampUnion = allUnion;
            span.FullUnion = allUnion;
            span.PlacedCount = placedCount;
            return span;
        }

        // Monotone fixed-point solver: dy only increases to clear distinct predecessors, so it terminates in at most
        // placedCount passes with mathematically zero overlap against every predecessor.
        private float SolveUpward(in FloatingTextRect rect, float dx, float startDy, int placedStart, int placedCount,
            int itemPriority, float spacing, float prioritySpacing)
        {
            float dy = startDy;
            for (int pass = 0; pass <= placedCount; pass++)
            {
                bool moved = false;
                for (int p = 0; p < placedCount; p++)
                {
                    var other = placed[placedStart + p];
                    float gap = itemPriority > 0 || placedPriorities[placedStart + p] > 0 ? prioritySpacing : spacing;
                    var shifted = rect.Offset(dx, dy);
                    if (!Horizontal(shifted, other) ||
                        !(shifted.YMin < other.YMax + gap && other.YMin < shifted.YMax + gap)) continue;
                    float needed = other.YMax + gap - rect.YMin;
                    if (needed > dy) { dy = needed; moved = true; }
                }
                if (!moved) break;
            }
            return dy;
        }

        private float ComputeSideNudge(in FloatingTextRect rect, int side, float floorDy, float maxNudge,
            int placedStart, int placedCount, float spacing, in FloatingTextRect safe)
        {
            var probe = rect.Offset(0f, floorDy);
            float needed = 0f;
            for (int p = 0; p < placedCount; p++)
            {
                var other = placed[placedStart + p];
                if (!probe.Overlaps(other, spacing)) continue;
                float edge = side > 0 ? (other.XMax + spacing - probe.XMin) : (other.XMin - spacing - probe.XMax);
                if (side > 0 ? edge > needed : edge < needed) needed = edge;
            }
            if (needed == 0f || Math.Abs(needed) > maxNudge) return 0f;
            if (settings.ClampToScreen && !safe.IsEmpty)
            {
                var moved = probe.Offset(needed, 0f);
                if (moved.XMin < safe.XMin || moved.XMax > safe.XMax) return 0f;
            }
            return needed;
        }

        private static bool Horizontal(in FloatingTextRect a, in FloatingTextRect b) => a.XMin < b.XMax && b.XMin < a.XMax;

        private static double EffectiveReadableAge(in FloatingTextLayoutItem item) =>
            item.ReadableAge > 0d ? Math.Min(item.Age, item.ReadableAge) : item.Age;

        private void RetireOverflow(int start, int count)
        {
            int max = Math.Max(1, settings.MaxPerGroup);
            int readable = 0;
            for (int i = 0; i < count; i++) if (!items[order[start + i]].Leaving) readable++;
            // Oldest lowest-priority ordinary displays retire first; the highest-ranked display of a group always stays.
            for (int i = count - 1; i >= 1 && readable > max; i--)
            {
                ref var item = ref items[order[start + i]];
                if (item.Leaving || item.Protected || EffectiveReadableAge(item) < settings.MinReadableSeconds) continue;
                item.RetireRequested = true;
                readable--;
            }
            if (!settings.CapProtectedOverflow || readable <= max) return;
            // Safety cap for all-crit bursts: only retire oldest protected items when protected displays alone exceed MaxPerGroup.
            int protectedReadable = 0;
            for (int i = 0; i < count; i++)
            {
                ref var item = ref items[order[start + i]];
                if (!item.Leaving && !item.RetireRequested && item.Protected) protectedReadable++;
            }
            for (int i = count - 1; i >= 1 && readable > max && protectedReadable > max; i--)
            {
                ref var item = ref items[order[start + i]];
                if (item.Leaving || item.RetireRequested || !item.Protected || EffectiveReadableAge(item) < settings.MinReadableSeconds) continue;
                item.RetireRequested = true;
                readable--;
                protectedReadable--;
            }
        }

        private static void Clamp(in FloatingTextRect union, in FloatingTextRect safe, bool hasFloor, float minFloorY,
            ref float dx, ref float dy)
        {
            if (union.IsEmpty || safe.IsEmpty) return;
            // Groups whose anchor is entirely off screen stay attached to their target.
            if (!union.Overlaps(new FloatingTextRect(safe.XMin - union.Width, safe.YMin - union.Height,
                    safe.XMax + union.Width, safe.YMax + union.Height))) return;
            if (union.XMax > safe.XMax) dx = safe.XMax - union.XMax;
            if (union.XMin + dx < safe.XMin) dx = safe.XMin - union.XMin;
            if (union.YMax > safe.YMax) dy = safe.YMax - union.YMax;
            if (union.YMin + dy < safe.YMin) dy = safe.YMin - union.YMin;
            // Never push live displays down across the target's head-protection line.
            if (hasFloor && union.YMin + dy < minFloorY) dy = Math.Max(dy, minFloorY - union.YMin);
        }

        private void Separate(int groupIndex, int placedGroupCount, float padding, in FloatingTextRect safe,
            ref float dx, ref float dy)
        {
            var group = groups[groupIndex];
            if (group.FullUnion.IsEmpty || group.PlacedCount == 0) return;

            for (int iteration = 0; iteration < 4; iteration++)
            {
                int hit = FindGroupCollision(group, dx, dy, placedGroupCount, padding, out var hitRect, out var selfRect);
                if (hit < 0) return;

                var other = groups[groupOrder[hit]];
                var otherUnion = other.FullUnion.Offset(other.Dx, other.Dy);
                var selfUnion = group.FullUnion.Offset(dx, dy);

                float up = hitRect.YMax + padding - selfRect.YMin;
                float upGroup = otherUnion.YMax + padding - selfUnion.YMin;
                float down = hitRect.YMin - padding - selfRect.YMax;
                float downGroup = otherUnion.YMin - padding - selfUnion.YMax;
                float left = hitRect.XMin - padding - selfRect.XMax;
                float leftGroup = otherUnion.XMin - padding - selfUnion.XMax;
                float right = hitRect.XMax + padding - selfRect.XMin;
                float rightGroup = otherUnion.XMax + padding - selfUnion.XMin;

                float bestX = 0f, bestY = 0f, bestCost = float.MaxValue;
                // Try both single-rect and whole-group clearance so popups cleanly hop past multi-row stacks.
                ConsiderGroupMove(group, dx, dy, 0f, up, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                ConsiderGroupMove(group, dx, dy, 0f, upGroup, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                ConsiderGroupMove(group, dx, dy, left, 0f, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                ConsiderGroupMove(group, dx, dy, leftGroup, 0f, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                ConsiderGroupMove(group, dx, dy, right, 0f, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                ConsiderGroupMove(group, dx, dy, rightGroup, 0f, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                if (bestCost == float.MaxValue)
                {
                    ConsiderGroupMove(group, dx, dy, 0f, down, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                    ConsiderGroupMove(group, dx, dy, 0f, downGroup, placedGroupCount, padding, safe, ref bestX, ref bestY, ref bestCost);
                }
                if (bestCost == float.MaxValue) return;
                dx += bestX; dy += bestY;
            }
        }

        private int FindGroupCollision(in GroupSpan group, float dx, float dy, int placedGroupCount, float padding,
            out FloatingTextRect otherRect, out FloatingTextRect selfRect)
        {
            otherRect = default; selfRect = default;
            var myUnion = group.FullUnion.Offset(dx, dy);
            for (int k = 0; k < placedGroupCount; k++)
            {
                var other = groups[groupOrder[k]];
                if (other.PlacedCount == 0) continue;
                var otherUnion = other.FullUnion.Offset(other.Dx, other.Dy);
                // Fast reject via FullUnion, then verify exact per-item rectangles so empty fountain air never blocks.
                if (!myUnion.Overlaps(otherUnion, padding)) continue;
                for (int a = 0; a < group.PlacedCount; a++)
                {
                    var ra = placed[group.PlacedStart + a].Offset(dx, dy);
                    for (int b = 0; b < other.PlacedCount; b++)
                    {
                        var rb = placed[other.PlacedStart + b].Offset(other.Dx, other.Dy);
                        if (!ra.Overlaps(rb, padding)) continue;
                        selfRect = ra; otherRect = rb;
                        return k;
                    }
                }
            }
            return -1;
        }

        private void ConsiderGroupMove(in GroupSpan group, float dx, float dy, float addX, float addY,
            int placedGroupCount, float padding, in FloatingTextRect safe,
            ref float bestX, ref float bestY, ref float bestCost)
        {
            float cost = Math.Abs(addX) + Math.Abs(addY);
            if (cost <= 0f || cost >= bestCost) return;
            float nx = dx + addX, ny = dy + addY;
            var live = group.ClampUnion.Offset(nx, ny);
            if (group.HasFloor && live.YMin < group.MinFloorY - 1e-3f) return;
            if (settings.ClampToScreen && !safe.IsEmpty)
            {
                if (live.XMin < safe.XMin - 1e-3f || live.XMax > safe.XMax + 1e-3f ||
                    live.YMin < safe.YMin - 1e-3f || live.YMax > safe.YMax + 1e-3f) return;
            }
            if (FindGroupCollision(group, nx, ny, placedGroupCount, padding, out _, out _) >= 0) return;
            bestX = addX; bestY = addY; bestCost = cost;
        }

        // Allocation-free total-order sort (comparers break every tie by index).
        private static void Sort(int[] keys, int count, IComparer<int> comparer)
        {
            if (count <= 32)
            {
                for (int i = 1; i < count; i++)
                {
                    int value = keys[i], j = i - 1;
                    while (j >= 0 && comparer.Compare(keys[j], value) > 0) { keys[j + 1] = keys[j]; j--; }
                    keys[j + 1] = value;
                }
                return;
            }
            for (int i = count / 2 - 1; i >= 0; i--) SiftDown(keys, i, count, comparer);
            for (int end = count - 1; end > 0; end--)
            {
                (keys[0], keys[end]) = (keys[end], keys[0]);
                SiftDown(keys, 0, end, comparer);
            }
        }

        private static void SiftDown(int[] keys, int root, int count, IComparer<int> comparer)
        {
            while (true)
            {
                int child = root * 2 + 1;
                if (child >= count) return;
                if (child + 1 < count && comparer.Compare(keys[child], keys[child + 1]) < 0) child++;
                if (comparer.Compare(keys[root], keys[child]) >= 0) return;
                (keys[root], keys[child]) = (keys[child], keys[root]);
                root = child;
            }
        }

        private void EnsureGroupCapacity(int needed)
        {
            if (groups.Length >= needed) return;
            int size = Math.Max(needed, groups.Length * 2);
            Array.Resize(ref groups, size);
            Array.Resize(ref groupOrder, size);
        }

        private void EnsurePlacedCapacity(int needed)
        {
            if (placed.Length >= needed) return;
            int size = Math.Max(needed, placed.Length * 2);
            Array.Resize(ref placed, size);
            Array.Resize(ref placedPriorities, size);
            Array.Resize(ref placedFocus, size);
        }

        private sealed class ScatterPriorityComparer : IComparer<int>
        {
            private readonly FloatingTextLayout owner;
            public ScatterPriorityComparer(FloatingTextLayout owner) => this.owner = owner;
            public int Compare(int x, int y)
            {
                ref var a = ref owner.items[x];
                ref var b = ref owner.items[y];
                int c = b.IsFocus.CompareTo(a.IsFocus);
                if (c != 0) return c;
                c = a.Leaving.CompareTo(b.Leaving); // live displays claim slots before leaving ghosts
                if (c != 0) return c;
                c = b.Priority.CompareTo(a.Priority);
                if (c != 0) return c;
                c = b.HasLockedOffset.CompareTo(a.HasLockedOffset); // already-placed displays stay anchored
                if (c != 0) return c;
                c = b.Order.CompareTo(a.Order);
                return c != 0 ? c : x.CompareTo(y);
            }
        }

        private sealed class ItemComparer : IComparer<int>
        {
            private readonly FloatingTextLayout owner;
            public ItemComparer(FloatingTextLayout owner) => this.owner = owner;
            public int Compare(int x, int y)
            {
                ref var a = ref owner.items[x];
                ref var b = ref owner.items[y];
                int c = a.Group.CompareTo(b.Group);
                if (c != 0) return c;
                // Keep priority and creation order invariant across fade-out so fading crits dissolve in place instead of
                // jumping above every live display to the top of the screen.
                c = b.Priority.CompareTo(a.Priority);
                if (c != 0) return c;
                c = b.Order.CompareTo(a.Order); // newest first within equal priority
                return c != 0 ? c : x.CompareTo(y);
            }
        }

        private sealed class GroupComparer : IComparer<int>
        {
            private readonly FloatingTextLayout owner;
            public GroupComparer(FloatingTextLayout owner) => this.owner = owner;
            public int Compare(int x, int y)
            {
                ref var a = ref owner.groups[x];
                ref var b = ref owner.groups[y];
                int c = b.Priority.CompareTo(a.Priority);
                if (c != 0) return c;
                c = a.Oldest.CompareTo(b.Oldest); // established groups keep their place
                if (c != 0) return c;
                c = a.Id.CompareTo(b.Id);
                return c != 0 ? c : x.CompareTo(y);
            }
        }
    }
}
