using System;
using NUnit.Framework;
using ZeroEngine.GameFeel;

namespace ZeroEngine.GameFeel.Tests
{
    public sealed class FloatingTextLayoutTests
    {
        private static readonly FloatingTextScreen Screen = new(new FloatingTextRect(0f, 0f, 1920f, 1080f));

        private static FloatingTextLayoutItem Item(ulong group, long order, float x, float y,
            float w = 200f, float h = 40f, double age = 1d, bool isProtected = false, int priority = 0) => new()
        {
            Group = group, Order = order, Age = age, Protected = isProtected, Priority = priority,
            Bounds = new FloatingTextRect(x - w * .5f, y, x + w * .5f, y + h),
        };

        private static FloatingTextRect Final(in FloatingTextLayoutItem item) => item.Bounds.Offset(item.OffsetX, item.OffsetY);

        [Test]
        public void StacksSameGroupWithoutOverlapAndKeepsNewestInPlace()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.VerticalStack, SpacingPixels = 6f, MaxPerGroup = 8
            });
            var items = new[] { Item(1, 1, 900f, 500f), Item(1, 2, 910f, 505f), Item(1, 3, 905f, 502f) };
            layout.Solve(items, items.Length, Screen);

            Assert.That(items[2].OffsetX, Is.Zero);
            Assert.That(items[2].OffsetY, Is.Zero, "the newest display keeps its natural position");
            for (int a = 0; a < items.Length; a++)
            for (int b = a + 1; b < items.Length; b++)
                Assert.That(Final(items[a]).Overlaps(Final(items[b])), Is.False, $"{a} overlaps {b}");
            Assert.That(Final(items[1]).YMin, Is.GreaterThanOrEqualTo(Final(items[2]).YMax + 6f - 1e-3f));
            Assert.That(Final(items[0]).YMin, Is.GreaterThanOrEqualTo(Final(items[1]).YMax + 6f - 1e-3f));
        }

        [Test]
        public void FourRectangleCascadeStillTerminatesWithZeroOverlap()
        {
            // Regression for Astra's 4-rect counterexample where a fixed 2-pass scan left D overlapping A.
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.VerticalStack, SpacingPixels = 6f, MaxPerGroup = 8
            });
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 4, Bounds = new FloatingTextRect(100, 32, 200, 42) },
                new FloatingTextLayoutItem { Group = 1, Order = 3, Bounds = new FloatingTextRect(100, 16, 200, 26) },
                new FloatingTextLayoutItem { Group = 1, Order = 2, Bounds = new FloatingTextRect(100, 0, 200, 10) },
                new FloatingTextLayoutItem { Group = 1, Order = 1, Bounds = new FloatingTextRect(100, 0, 200, 10) },
            };
            layout.Solve(items, items.Length, Screen);
            for (int a = 0; a < items.Length; a++)
            for (int b = a + 1; b < items.Length; b++)
                Assert.That(Final(items[a]).Overlaps(Final(items[b]), 6f - 1e-3f), Is.False, $"{a} overlaps {b}");
            Assert.That(Final(items[3]).YMin, Is.GreaterThanOrEqualTo(48f - 1e-3f));
        }

        [Test]
        public void HigherPriorityDisplayKeepsFocalPositionOverNewerOrdinaryHit()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.VerticalStack, SpacingPixels = 6f, PrioritySpacingPixels = 8f, MaxPerGroup = 8
            });
            var items = new[]
            {
                Item(1, 1, 900f, 500f, w: 300f, h: 70f, priority: 2, isProtected: true),
                Item(1, 2, 900f, 500f, w: 200f, h: 40f, priority: 0),
            };
            layout.Solve(items, items.Length, Screen);
            Assert.That(items[0].OffsetY, Is.Zero, "critical/priority hit keeps focal spot");
            Assert.That(Final(items[1]).YMin, Is.GreaterThanOrEqualTo(Final(items[0]).YMax + 8f - 1e-3f));
        }

        [Test]
        public void RespectsTargetHeadFloorAndFountainOutwardSideNudgeNeverFlips()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Fountain, SpacingPixels = 4f, MaxSideNudgePixels = 64f,
                TargetHeadPaddingPixels = 12f, MaxPerGroup = 8
            });
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 2, SideSign = 1, FloorY = 500f, HasFloor = true, Bounds = new FloatingTextRect(800, 490, 960, 530) },
                new FloatingTextLayoutItem { Group = 1, Order = 1, SideSign = -1, FloorY = 500f, HasFloor = true, Bounds = new FloatingTextRect(750, 490, 840, 530) },
            };
            layout.Solve(items, items.Length, Screen);
            Assert.That(Final(items[0]).YMin, Is.GreaterThanOrEqualTo(512f - 1e-3f), "must stay above target head floor");
            Assert.That(Final(items[1]).YMin, Is.GreaterThanOrEqualTo(512f - 1e-3f));
            Assert.That(items[1].OffsetX, Is.LessThanOrEqualTo(0f), "left-born display may only nudge further left");
            Assert.That(Final(items[0]).Overlaps(Final(items[1]), 4f - 1e-3f), Is.False);
        }

        [Test]
        public void CrossGroupSeparationNeverPushesOutOfScreenWhenBlocked()
        {
            var tightScreen = new FloatingTextScreen(new FloatingTextRect(0f, 0f, 220f, 100f));
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { GroupPaddingPixels = 8f, ClampToScreen = true });
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 1, Bounds = new FloatingTextRect(10, 10, 210, 90) },
                new FloatingTextLayoutItem { Group = 2, Order = 2, Bounds = new FloatingTextRect(10, 10, 210, 90) },
            };
            layout.Solve(items, items.Length, tightScreen);
            var b = Final(items[1]);
            Assert.That(b.XMin, Is.GreaterThanOrEqualTo(-1e-3f));
            Assert.That(b.XMax, Is.LessThanOrEqualTo(220f + 1e-3f));
            Assert.That(b.YMin, Is.GreaterThanOrEqualTo(-1e-3f));
            Assert.That(b.YMax, Is.LessThanOrEqualTo(100f + 1e-3f));
        }

        [Test]
        public void ClampsWholeGroupInsideSafeRectangle()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { MaxPerGroup = 8 });
            var items = new[] { Item(7, 1, 1880f, 500f), Item(7, 2, 1890f, 500f) };
            layout.Solve(items, items.Length, Screen);

            Assert.That(items[0].OffsetX, Is.EqualTo(items[1].OffsetX), "the group moves as one");
            Assert.That(Final(items[0]).XMax, Is.LessThanOrEqualTo(1920f + 1e-3f));
            Assert.That(Final(items[1]).XMax, Is.LessThanOrEqualTo(1920f + 1e-3f));
            Assert.That(Final(items[0]).Overlaps(Final(items[1])), Is.False);
        }

        [Test]
        public void LeavesGroupsWhoseAnchorIsFarOffScreen()
        {
            var layout = new FloatingTextLayout();
            var items = new[] { Item(3, 1, 5000f, 500f) };
            layout.Solve(items, 1, Screen);
            Assert.That(items[0].OffsetX, Is.Zero);
        }

        [Test]
        public void RetiresOldestOrdinaryDisplaysBeyondGroupCapacity()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { MaxPerGroup = 2, MinReadableSeconds = .2f });
            var items = new[]
            {
                Item(1, 1, 900f, 500f, isProtected: true),
                Item(1, 2, 900f, 500f, age: .05),
                Item(1, 3, 900f, 500f),
                Item(1, 4, 900f, 500f),
                Item(1, 5, 900f, 500f),
            };
            layout.Solve(items, items.Length, Screen);

            Assert.That(items[0].RetireRequested, Is.False, "protected displays are never retired early");
            Assert.That(items[1].RetireRequested, Is.False, "displays younger than the readable minimum stay");
            Assert.That(items[2].RetireRequested, Is.True);
            Assert.That(items[3].RetireRequested, Is.True);
            Assert.That(items[4].RetireRequested, Is.False, "the newest display of a group is always kept");
        }

        [Test]
        public void RetiresOldestProtectedDisplaysOnlyWhenProtectedCountExceedsMaxPerGroup()
        {
            var capped = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Scatter, MaxPerGroup = 2, MinReadableSeconds = .2f, CapProtectedOverflow = true
            });
            var items = new[]
            {
                Item(1, 1, 900f, 500f, isProtected: true, priority: 2),
                Item(1, 2, 900f, 500f, isProtected: true, priority: 2),
                Item(1, 3, 900f, 500f, isProtected: true, priority: 2),
                Item(1, 4, 900f, 500f, isProtected: true, priority: 2),
            };
            capped.Solve(items, items.Length, Screen);

            Assert.That(items[0].RetireRequested, Is.True, "oldest protected crit retires when all-crit group overflows MaxPerGroup");
            Assert.That(items[1].RetireRequested, Is.True);
            Assert.That(items[2].RetireRequested, Is.False);
            Assert.That(items[3].RetireRequested, Is.False, "newest protected crit always stays");

            var uncapped = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Scatter, MaxPerGroup = 2, MinReadableSeconds = .2f, CapProtectedOverflow = false
            });
            uncapped.Solve(items, items.Length, Screen);
            for (int i = 0; i < items.Length; i++)
                Assert.That(items[i].RetireRequested, Is.False, "CapProtectedOverflow=false preserves all protected displays");
        }

        [Test]
        public void SeparatesNeighbouringGroups()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { GroupPaddingPixels = 8f });
            var items = new[] { Item(1, 1, 900f, 500f), Item(2, 2, 950f, 510f) };
            layout.Solve(items, items.Length, Screen);
            Assert.That(Final(items[0]).Overlaps(Final(items[1]), 8f - 1e-3f), Is.False);
            Assert.That(items[0].OffsetX == 0f && items[0].OffsetY == 0f, Is.True, "the established group keeps its place");
        }

        [Test]
        public void SeparatesNeighbouringGroupsNearTopEdgeWithoutClipping()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { GroupPaddingPixels = 8f });
            var items = new[] { Item(1, 1, 1800f, 1035f), Item(2, 2, 1805f, 1035f) };
            layout.Solve(items, items.Length, Screen);
            var a = Final(items[0]); var b = Final(items[1]);
            Assert.That(a.Overlaps(b, 8f - 1e-3f), Is.False);
            Assert.That(b.YMax, Is.LessThanOrEqualTo(1080f + 1e-3f), "top-edge separation must stay inside the safe area");
            Assert.That(b.XMax, Is.LessThanOrEqualTo(1920f + 1e-3f));
        }

        [Test]
        public void LeavingDisplaysDoNotPullLiveGroupDown()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { MaxPerGroup = 4, SpacingPixels = 6f });
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 1, Age = 1.0, Leaving = true, Bounds = new FloatingTextRect(800, 1020, 1000, 1060) },
                new FloatingTextLayoutItem { Group = 1, Order = 2, Age = 1.0, Leaving = true, Bounds = new FloatingTextRect(800, 1020, 1000, 1060) },
                new FloatingTextLayoutItem { Group = 1, Order = 3, Age = .1, Leaving = false, Bounds = new FloatingTextRect(800, 600, 1000, 640) },
            };
            layout.Solve(items, items.Length, Screen);
            Assert.That(items[2].OffsetY, Is.Zero, "leaving ghosts near the top must not drag a live display downward");
        }

        [Test]
        public void NeighbouringGroupAvoidsLeavingDisplaysToo()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { GroupPaddingPixels = 8f });
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 1, Age = 1.0, Leaving = true, Bounds = new FloatingTextRect(800, 600, 1000, 650) },
                new FloatingTextLayoutItem { Group = 1, Order = 2, Age = .1, Leaving = false, Bounds = new FloatingTextRect(800, 540, 1000, 580) },
                new FloatingTextLayoutItem { Group = 0, Order = 3, Age = .1, Leaving = false, Bounds = new FloatingTextRect(850, 605, 960, 645) },
            };
            layout.Solve(items, items.Length, Screen);
            Assert.That(Final(items[2]).Overlaps(Final(items[0]), 8f - 1e-3f), Is.False,
                "cross-group text must avoid fading displays as well as live ones");
        }

        [Test]
        public void CrossGroupSeparationHopsOverTallStackAndNeverDropsBelowTargetFloor()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Fountain, GroupPaddingPixels = 10f, TargetHeadPaddingPixels = 12f
            });
            // Three stacked boss crits occupying Y=562..800 near the right edge, plus a boss-head popup sharing Y=562.
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 1, Priority = 2, FloorY = 550f, HasFloor = true, Bounds = new FloatingTextRect(1400, 562, 1880, 632) },
                new FloatingTextLayoutItem { Group = 1, Order = 2, Priority = 2, FloorY = 550f, HasFloor = true, Bounds = new FloatingTextRect(1400, 562, 1880, 632) },
                new FloatingTextLayoutItem { Group = 1, Order = 3, Priority = 2, FloorY = 550f, HasFloor = true, Bounds = new FloatingTextRect(1400, 562, 1880, 632) },
                new FloatingTextLayoutItem { Group = 0, Order = 4, Priority = 0, FloorY = 550f, HasFloor = true, Bounds = new FloatingTextRect(1720, 562, 1840, 602) },
            };
            layout.Solve(items, items.Length, Screen);
            var popup = Final(items[3]);
            Assert.That(popup.YMin, Is.GreaterThanOrEqualTo(562f - 1e-3f), "popup must never drop onto the boss body below target head floor");
            Assert.That(popup.YMax, Is.LessThanOrEqualTo(1080f + 1e-3f));
            for (int i = 0; i < 3; i++)
                Assert.That(popup.Overlaps(Final(items[i]), 10f - 1e-3f), Is.False);
        }

        [Test]
        public void LeavingCriticalDissolvesInPlaceWithoutJumpingAboveLiveOrdinaryNumbers()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { SpacingPixels = 5f, PrioritySpacingPixels = 8f });
            var items = new[]
            {
                new FloatingTextLayoutItem { Group = 1, Order = 1, Priority = 2, Leaving = true, Bounds = new FloatingTextRect(800, 560, 1200, 630) },
                new FloatingTextLayoutItem { Group = 1, Order = 2, Priority = 0, Leaving = false, Bounds = new FloatingTextRect(900, 580, 1100, 620) },
            };
            layout.Solve(items, items.Length, Screen);
            Assert.That(Final(items[0]).YMin, Is.LessThan(Final(items[1]).YMin),
                "a fading critical keeps its priority order and dissolves in place instead of teleporting to the top");
        }

        [Test]
        public void ScatterModePreservesFree2DPositionsClampsIndividuallyAndRetiresOverflow()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Scatter, MaxPerGroup = 2, MinReadableSeconds = .2f, ClampToScreen = true
            });
            var items = new[]
            {
                // Two overlapping items in the middle must NOT be forced into a vertical stack.
                Item(1, 3, 900f, 500f, w: 240f, h: 40f, age: .1),
                Item(1, 2, 930f, 510f, w: 240f, h: 40f, age: .3),
                // Oldest ordinary beyond MaxPerGroup retires early; near right edge clamps individually.
                Item(1, 1, 1890f, 500f, w: 240f, h: 40f, age: .5),
            };
            layout.Solve(items, items.Length, Screen);

            Assert.That(items[0].OffsetX, Is.Zero);
            Assert.That(items[0].OffsetY, Is.Zero);
            Assert.That(items[1].OffsetX, Is.Zero, "Scatter mode keeps free 2D trajectories instead of stacking");
            Assert.That(items[1].OffsetY, Is.Zero);
            Assert.That(Final(items[2]).XMax, Is.LessThanOrEqualTo(1920f + 1e-3f), "edge display clamps individually");
            Assert.That(items[2].RetireRequested, Is.True, "oldest ordinary beyond MaxPerGroup still retires");
        }

        [Test]
        public void ScatterAssistProtectsHeroFocusRespectsFloorAndLocksOffsetWithoutJumping()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings
            {
                Mode = FloatingTextLayoutMode.Scatter, ScatterAssist = true, ScatterGapPixels = 4f,
                ScatterMaxHorizontalNudgePixels = 48f, TargetHeadPaddingPixels = 12f, MaxPerGroup = 12, ClampToScreen = true
            });
            var items = new[]
            {
                new FloatingTextLayoutItem
                {
                    Group = 1, Order = 2, Priority = 2, IsFocus = true, SideSign = 1, FloorY = 500f, HasFloor = true,
                    Bounds = new FloatingTextRect(800, 495, 1000, 545), ContentVersion = 1,
                },
                new FloatingTextLayoutItem
                {
                    Group = 1, Order = 1, Priority = 2, IsFocus = false, SideSign = 1, FloorY = 500f, HasFloor = true,
                    Bounds = new FloatingTextRect(810, 515, 990, 555), ContentVersion = 1,
                },
            };
            layout.Solve(items, items.Length, Screen);

            var hero = Final(items[0]);
            var secondary = Final(items[1]);
            Assert.That(hero.YMin, Is.GreaterThanOrEqualTo(512f - 1e-3f), "hero stays above target head floor");
            Assert.That(hero.Overlaps(secondary, 4f - 1e-3f), Is.False, "secondary crit avoids overlapping hero focus");
            Assert.That(Math.Abs(items[1].OffsetX), Is.LessThanOrEqualTo(48f + 1e-3f), "ScatterAssist horizontal nudge never breaches MaxHorizontalNudge");
            Assert.That(items[1].HasLockedOffset, Is.True);

            float lockedX = items[1].LockedOffsetX, lockedY = items[1].LockedOffsetY;
            // Next frame: natural position drifts slightly; locked offset stays identical so the display never jumps slots.
            items[1].Bounds = items[1].Bounds.Offset(0f, 12f);
            long before = GC.GetAllocatedBytesForCurrentThread();
            layout.Solve(items, items.Length, Screen);
            Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.Zero);
            Assert.That(items[1].OffsetX, Is.EqualTo(lockedX).Within(1e-3f));
            Assert.That(items[1].OffsetY, Is.EqualTo(lockedY).Within(1e-3f));
        }

        [Test]
        public void IsDeterministicAndDoesNotAllocateAfterWarmup()
        {
            var layout = new FloatingTextLayout(new FloatingTextLayoutSettings { MaxPerGroup = 6 });
            var items = new FloatingTextLayoutItem[64];
            void Fill()
            {
                for (int i = 0; i < items.Length; i++)
                    items[i] = Item((ulong)(i % 8 + 1), i + 1, 200f + (i % 8) * 180f, 400f + (i % 3) * 7f);
            }
            Fill();
            layout.Solve(items, items.Length, Screen);
            var first = (FloatingTextLayoutItem[])items.Clone();
            Fill();
            long before = GC.GetAllocatedBytesForCurrentThread();
            layout.Solve(items, items.Length, Screen);
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            for (int i = 0; i < items.Length; i++)
            {
                Assert.That(items[i].OffsetX, Is.EqualTo(first[i].OffsetX));
                Assert.That(items[i].OffsetY, Is.EqualTo(first[i].OffsetY));
                Assert.That(items[i].RetireRequested, Is.EqualTo(first[i].RetireRequested));
            }
            Assert.That(allocated, Is.Zero);
        }
    }
}
