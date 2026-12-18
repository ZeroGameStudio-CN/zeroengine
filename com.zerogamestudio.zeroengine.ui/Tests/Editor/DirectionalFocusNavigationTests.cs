using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ZeroEngine.UI.Tests
{
    public sealed class DirectionalFocusNavigationTests
    {
        private RectTransform root;

        [SetUp]
        public void SetUp() => root = Rect("Panel", null, Vector2.zero);

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(root.gameObject);

        [Test]
        public void SearchesWithinPanelAndHonorsFocusablePreferredTarget()
        {
            var current = Button("Current", root, Vector2.zero);
            var sameColumn = Button("Same column", root, Vector2.down * 110);
            var diagonal = Button("Diagonal", root, new Vector2(65, -60));
            var excluded = Button("Pointer only", root, Vector2.down * 45);
            excluded.navigation = new Navigation { mode = Navigation.Mode.None };
            var disabled = Button("Disabled", root, Vector2.down * 20);
            disabled.enabled = false;
            var otherRoot = Rect("Other panel", null, Vector2.zero);
            try
            {
                var outside = Button("Foreign", otherRoot, Vector2.down * 30);
                var navigation = new DirectionalFocusNavigation(root);
                Assert.That(navigation.FindNext(current, MoveDirection.Down, outside), Is.SameAs(sameColumn));
                Assert.That(navigation.FindNext(current, MoveDirection.Down, diagonal), Is.SameAs(diagonal));
                Assert.That(navigation.FindNext(current, MoveDirection.Down, excluded), Is.SameAs(sameColumn));
            }
            finally { Object.DestroyImmediate(otherRoot.gameObject); }
        }

        [Test]
        public void WrapIsScopedAndOptional()
        {
            var first = Button("First", root, Vector2.zero);
            var last = Button("Last", root, Vector2.down * 115);
            Assert.That(new DirectionalFocusNavigation(root).FindNext(last, MoveDirection.Down), Is.Null);
            Assert.That(new DirectionalFocusNavigation(root, wrapAround: true).FindNext(last, MoveDirection.Down),
                Is.SameAs(first));
        }

        [Test]
        public void ReturningToScrollContentRestoresOnlyAnEligibleRow()
        {
            var previousTab = Button("Tab", root, Vector2.up * 75);
            var scroll = Rect("List", root, Vector2.zero).gameObject.AddComponent<ScrollRect>();
            scroll.content = Rect("Content", (RectTransform)scroll.transform, Vector2.zero);
            var first = Button("First", scroll.content, Vector2.zero);
            var remembered = Button("Remembered", scroll.content, Vector2.down * 50);
            var navigation = new DirectionalFocusNavigation(root);

            navigation.RecordMove(remembered, previousTab);
            Assert.That(navigation.FindNext(previousTab, MoveDirection.Down), Is.SameAs(remembered));
            remembered.interactable = false;
            Assert.That(navigation.FindNext(previousTab, MoveDirection.Down), Is.SameAs(first));
            remembered.interactable = true;
            Assert.That(navigation.FindNext(previousTab, MoveDirection.Down), Is.SameAs(first));
            navigation.RecordMove(remembered, previousTab);
            scroll.enabled = false;
            Assert.That(navigation.FindNext(previousTab, MoveDirection.Down), Is.SameAs(first));
        }

        [Test]
        public void SideBySideScrollColumnsWithWideFooterAndCornerButtonsNavigateIntuitively()
        {
            var modeScroll = Scroll("ModeScroll", root, new Vector2(-600, 100), new Vector2(350, 600));
            var trackScroll = Scroll("TrackScroll", root, new Vector2(-250, 100), new Vector2(350, 600));

            var mode0 = Button("Mode0", modeScroll.content, new Vector2(0, 260), new Vector2(250, 60));
            var mode1 = Button("Mode1", modeScroll.content, new Vector2(0, 180), new Vector2(250, 60));
            var mode2 = Button("Mode2", modeScroll.content, new Vector2(0, 100), new Vector2(250, 60));
            var mode3 = Button("Mode3", modeScroll.content, new Vector2(0, 20), new Vector2(250, 60));
            var mode4 = Button("Mode4", modeScroll.content, new Vector2(0, -60), new Vector2(250, 60));

            var track0 = Button("Track0", trackScroll.content, new Vector2(0, 260), new Vector2(250, 60));
            var track1 = Button("Track1", trackScroll.content, new Vector2(0, 180), new Vector2(250, 60));

            var start = Button("Start", root, new Vector2(0, -325), new Vector2(500, 100));
            var exit = Button("Exit", root, new Vector2(880, 460), new Vector2(75, 75));
            var help = Button("Help", root, new Vector2(880, -460), new Vector2(75, 75));

            var nav = new DirectionalFocusNavigation(root, wrapAround: true);

            // Vertical moves from a side-by-side scroll column never leak into the adjacent scroll column.
            Assert.That(nav.FindNext(track1, MoveDirection.Down), Is.SameAs(start));
            Assert.That(nav.FindNext(mode4, MoveDirection.Down), Is.SameAs(start));
            Assert.That(nav.FindNext(track1, MoveDirection.Up), Is.SameAs(track0));

            // Top items wrap cleanly inside their own scroll column instead of flying sideways to top-right Exit.
            Assert.That(nav.FindNext(track0, MoveDirection.Up), Is.SameAs(track1));
            Assert.That(nav.FindNext(mode0, MoveDirection.Up), Is.SameAs(mode4));

            // Horizontal transitions between sibling columns and bottom/corner actions stay natural.
            Assert.That(nav.FindNext(mode4, MoveDirection.Right), Is.SameAs(track1));
            Assert.That(nav.FindNext(mode0, MoveDirection.Right), Is.SameAs(track0));
            Assert.That(nav.FindNext(track1, MoveDirection.Left), Is.SameAs(mode1));
            nav.RecordMove(mode4, track1);
            Assert.That(nav.FindNext(track1, MoveDirection.Left), Is.SameAs(mode4));

            Assert.That(nav.FindNext(start, MoveDirection.Up), Is.SameAs(track1));
            Assert.That(nav.FindNext(start, MoveDirection.Right), Is.SameAs(help));
            Assert.That(nav.FindNext(help, MoveDirection.Left), Is.SameAs(start));
            Assert.That(nav.FindNext(help, MoveDirection.Up), Is.SameAs(exit));
            Assert.That(nav.FindNext(exit, MoveDirection.Down), Is.SameAs(help));
            Assert.That(nav.FindNext(exit, MoveDirection.Left), Is.SameAs(track0));
            Assert.That(nav.FindNext(start, MoveDirection.Down), Is.Null);
        }

        [Test]
        public void AsymmetricNarrowRowReachesOffsetWideButtonAndHandlesTwoSideBySideCards()
        {
            var affixScrollA = Scroll("AffixScrollA", root, new Vector2(-350, -100), new Vector2(540, 480));
            var affixScrollB = Scroll("AffixScrollB", root, new Vector2(350, -100), new Vector2(540, 480));

            var upgradeA = Button("UpgradeA", root, new Vector2(-230, 340), new Vector2(280, 50));
            var slotsA = new[]
            {
                Button("A_I", root, new Vector2(-475, 220), new Vector2(60, 60)),
                Button("A_II", root, new Vector2(-395, 220), new Vector2(60, 60)),
                Button("A_III", root, new Vector2(-315, 220), new Vector2(60, 60)),
                Button("A_IV", root, new Vector2(-235, 220), new Vector2(60, 60)),
            };
            var affixA1 = Button("AffixA1", affixScrollA.content, new Vector2(0, 180), new Vector2(500, 56));
            var affixA2 = Button("AffixA2", affixScrollA.content, new Vector2(0, 110), new Vector2(500, 56));

            var upgradeB = Button("UpgradeB", root, new Vector2(470, 340), new Vector2(280, 50));
            var slotsB = new[]
            {
                Button("B_I", root, new Vector2(225, 220), new Vector2(60, 60)),
                Button("B_II", root, new Vector2(305, 220), new Vector2(60, 60)),
                Button("B_III", root, new Vector2(385, 220), new Vector2(60, 60)),
                Button("B_IV", root, new Vector2(465, 220), new Vector2(60, 60)),
            };
            var affixB1 = Button("AffixB1", affixScrollB.content, new Vector2(0, 180), new Vector2(500, 56));
            Button("AffixB2", affixScrollB.content, new Vector2(0, 110), new Vector2(500, 56));

            var nav = new DirectionalFocusNavigation(root, wrapAround: true);

            foreach (var slot in slotsA)
            {
                Assert.That(nav.FindNext(slot, MoveDirection.Up), Is.SameAs(upgradeA));
                Assert.That(nav.FindNext(slot, MoveDirection.Down), Is.SameAs(affixA1));
            }
            foreach (var slot in slotsB)
            {
                Assert.That(nav.FindNext(slot, MoveDirection.Up), Is.SameAs(upgradeB));
                Assert.That(nav.FindNext(slot, MoveDirection.Down), Is.SameAs(affixB1));
            }

            Assert.That(nav.FindNext(upgradeA, MoveDirection.Down), Is.SameAs(slotsA[3]));
            Assert.That(nav.FindNext(upgradeB, MoveDirection.Down), Is.SameAs(slotsB[3]));
            Assert.That(nav.FindNext(slotsA[3], MoveDirection.Right), Is.SameAs(slotsB[0]));
            Assert.That(nav.FindNext(affixA1, MoveDirection.Right), Is.SameAs(affixB1));
            Assert.That(nav.FindNext(affixA2, MoveDirection.Down), Is.SameAs(affixA1));
        }

        [TestCase(6)]
        [TestCase(10)]
        public void DiagonalMenuStepsAndWrapsEndToEndWithoutHardcoding(int count)
        {
            var items = new Button[count];
            for (int i = 0; i < count; i++)
                items[i] = Button($"Diag{i}", root, new Vector2(-50f - 42.43f * i, -84.85f * i), new Vector2(230f, 80f));
            Button("UnrelatedCorner", root, new Vector2(800f, 300f), new Vector2(60f, 60f));

            var nav = new DirectionalFocusNavigation(root, wrapAround: true);

            for (int i = 0; i < count; i++)
            {
                Assert.That(nav.FindNext(items[i], MoveDirection.Down), Is.SameAs(items[(i + 1) % count]));
                Assert.That(nav.FindNext(items[i], MoveDirection.Up), Is.SameAs(items[(i - 1 + count) % count]));
            }
        }

        [Test]
        public void VariableWidthRowsAndWideBannersNeverSkipAdjacentRows()
        {
            var banner = Button("Banner", root, new Vector2(0, 200), new Vector2(1000, 50));
            var narrowLeft = Button("NarrowLeft", root, new Vector2(-450, 120), new Vector2(100, 50));
            var wideBottom = Button("WideBottom", root, new Vector2(0, 40), new Vector2(1000, 50));

            var nav = new DirectionalFocusNavigation(root, wrapAround: true);
            Assert.That(nav.FindNext(banner, MoveDirection.Down), Is.SameAs(narrowLeft));
            Assert.That(nav.FindNext(narrowLeft, MoveDirection.Down), Is.SameAs(wideBottom));
            Assert.That(nav.FindNext(wideBottom, MoveDirection.Up), Is.SameAs(narrowLeft));
        }

        [Test]
        public void RaggedGridAndGridWithHoleNavigateAndWrapCleanly()
        {
            var r0 = new[]
            {
                Button("R0C0", root, new Vector2(0, 200), new Vector2(80, 60)),
                Button("R0C1", root, new Vector2(100, 200), new Vector2(80, 60)),
                Button("R0C2", root, new Vector2(200, 200), new Vector2(80, 60)),
                Button("R0C3", root, new Vector2(300, 200), new Vector2(80, 60)),
            };
            var r1 = new[]
            {
                Button("R1C0", root, new Vector2(0, 100), new Vector2(80, 60)),
                Button("R1C1", root, new Vector2(100, 100), new Vector2(80, 60)),
                Button("R1C2", root, new Vector2(200, 100), new Vector2(80, 60)),
                Button("R1C3", root, new Vector2(300, 100), new Vector2(80, 60)),
            };
            var r2 = new[]
            {
                Button("R2C0", root, new Vector2(0, 0), new Vector2(80, 60)),
                Button("R2C1", root, new Vector2(100, 0), new Vector2(80, 60)),
            };

            var nav = new DirectionalFocusNavigation(root, wrapAround: true);
            Assert.That(nav.FindNext(r1[3], MoveDirection.Down), Is.SameAs(r2[1]));
            Assert.That(nav.FindNext(r1[2], MoveDirection.Down), Is.SameAs(r2[1]));
            Assert.That(nav.FindNext(r2[0], MoveDirection.Down), Is.SameAs(r0[0]));
            Assert.That(nav.FindNext(r2[1], MoveDirection.Right), Is.SameAs(r2[0]));
            Assert.That(nav.FindNext(r1[3], MoveDirection.Right), Is.SameAs(r1[0]));

            // Internal disabled hole skips straight along the active column/row.
            r1[1].interactable = false;
            Assert.That(nav.FindNext(r0[1], MoveDirection.Down), Is.SameAs(r2[1]));
            Assert.That(nav.FindNext(r1[0], MoveDirection.Right), Is.SameAs(r1[2]));
        }

        [Test]
        public void StackedAndNestedScrollRectsRespectViewportOrientation()
        {
            var topScroll = Scroll("TopScroll", root, new Vector2(0, 200), new Vector2(600, 250));
            var botScroll = Scroll("BotScroll", root, new Vector2(0, -150), new Vector2(600, 250));
            var t0 = Button("T0", topScroll.content, new Vector2(-150, 50), new Vector2(120, 60));
            var t1 = Button("T1", topScroll.content, new Vector2(0, 50), new Vector2(120, 60));
            Button("B0", botScroll.content, new Vector2(-150, 50), new Vector2(120, 60));
            var b1 = Button("B1", botScroll.content, new Vector2(0, 50), new Vector2(120, 60));
            Button("B2", botScroll.content, new Vector2(150, 50), new Vector2(120, 60));

            var nav = new DirectionalFocusNavigation(root, wrapAround: true);
            Assert.That(nav.FindNext(t1, MoveDirection.Down), Is.SameAs(b1));
            Assert.That(nav.FindNext(t1, MoveDirection.Right), Is.SameAs(t0));

            // Nested inner horizontal scroll inside outer vertical scroll stays freely enterable.
            var innerScroll = Scroll("InnerScroll", botScroll.content, new Vector2(0, -60), new Vector2(520, 100));
            var inner0 = Button("Inner0", innerScroll.content, new Vector2(0, 0), new Vector2(120, 60));
            Assert.That(nav.FindNext(b1, MoveDirection.Down), Is.SameAs(inner0));
            Assert.That(nav.FindNext(inner0, MoveDirection.Up), Is.SameAs(b1));
        }

        [Test]
        public void RowJitterDoesNotHijackVerticalNavigation()
        {
            var a = Button("RowA", root, new Vector2(0, 0), new Vector2(100, 60));
            Button("RowB", root, new Vector2(120, -2), new Vector2(100, 60));
            Assert.That(new DirectionalFocusNavigation(root).FindNext(a, MoveDirection.Down), Is.Null);
        }

        [Test]
        public void BoundedBeamDominancePrefersNearIndentedNeighborOverDistantFooter()
        {
            var topLeft = Button("TopLeft", root, new Vector2(50, 930), new Vector2(100, 60));
            var subItem = Button("SubItem", root, new Vector2(205, 830), new Vector2(200, 60));
            Button("FarFooter", root, new Vector2(50, 80), new Vector2(100, 60));
            Assert.That(new DirectionalFocusNavigation(root).FindNext(topLeft, MoveDirection.Down), Is.SameAs(subItem));
        }

        [Test]
        public void DisjointOffAxisScoringHasNoNarrowTargetBias()
        {
            var origin = Button("Origin", root, new Vector2(200, 225), new Vector2(400, 50));
            var wideClose = Button("WideClose", root, new Vector2(620, 125), new Vector2(400, 50)); // q = 20
            Button("NarrowFar", root, new Vector2(460, 125), new Vector2(40, 50)); // q = 40
            Assert.That(new DirectionalFocusNavigation(root).FindNext(origin, MoveDirection.Down), Is.SameAs(wideClose));
        }

        [Test]
        public void SlightlyOverlappingSlantedCardsStepAndWrapCleanly()
        {
            var c0 = Button("Card0", root, new Vector2(0, 140), new Vector2(200, 80));
            var c1 = Button("Card1", root, new Vector2(-30, 70), new Vector2(200, 80));
            var c2 = Button("Card2", root, new Vector2(-60, 0), new Vector2(200, 80));
            var nav = new DirectionalFocusNavigation(root, wrapAround: true);
            Assert.That(nav.FindNext(c0, MoveDirection.Down), Is.SameAs(c1));
            Assert.That(nav.FindNext(c1, MoveDirection.Down), Is.SameAs(c2));
            Assert.That(nav.FindNext(c2, MoveDirection.Down), Is.SameAs(c0));
            Assert.That(nav.FindNext(c0, MoveDirection.Up), Is.SameAs(c2));
        }

        [Test]
        public void SpatialNavigationIsScaleInvariantAndHandlesDegenerateCases()
        {
            var single = Button("Only", root, Vector2.zero, new Vector2(100, 50));
            Assert.That(new DirectionalFocusNavigation(root, wrapAround: true).FindNext(single, MoveDirection.Down), Is.Null);

            // Scale a CHILD container under root (not root itself) to exercise genuine 0.001x local coordinates & off-axis scoring.
            var container1x = Rect("Scale1x", root, Vector2.zero, Vector2.zero);
            var containerTiny = Rect("ScaleTiny", root, Vector2.zero, Vector2.zero);
            containerTiny.localScale = Vector3.one * 0.001f;
            var a1 = Button("A1", container1x, Vector2.zero, Vector2.one);
            var b1 = Button("B1", container1x, new Vector2(2f, 2f), Vector2.one);
            Button("C1", container1x, new Vector2(4f, 1.5f), Vector2.one);
            Assert.That(new DirectionalFocusNavigation(container1x).FindNext(a1, MoveDirection.Right), Is.SameAs(b1));

            var aS = Button("AS", containerTiny, Vector2.zero, Vector2.one);
            var bS = Button("BS", containerTiny, new Vector2(2f, 2f), Vector2.one);
            Button("CS", containerTiny, new Vector2(4f, 1.5f), Vector2.one);
            var tinyNav = new DirectionalFocusNavigation(root, include: c => c.transform.IsChildOf(containerTiny));
            Assert.That(tinyNav.FindNext(aS, MoveDirection.Right), Is.SameAs(bS));

            // Collapsed zero-scale control must not steal focus.
            var collapsed = Button("Collapsed", container1x, new Vector2(0.5f, 0f), Vector2.one);
            collapsed.transform.localScale = Vector3.zero;
            Assert.That(new DirectionalFocusNavigation(container1x).FindNext(a1, MoveDirection.Right), Is.SameAs(b1));
        }

        [Test]
        public void ZeroGapTouchingItemsAreNeverSkippedByFartherNeighbors()
        {
            // Touching neighbor (PrimaryGap == 0) must strictly beat farther neighbor (PrimaryGap > 0).
            var origin = Button("Origin", root, new Vector2(50, 0), new Vector2(100, 10));
            var touching = Button("Touching", root, new Vector2(105, 0), new Vector2(10, 10));
            Button("Farther", root, new Vector2(161, 0), new Vector2(100, 10));
            Assert.That(new DirectionalFocusNavigation(root).FindNext(origin, MoveDirection.Right), Is.SameAs(touching));
        }

        [Test]
        public void DualReviewGeometricCounterexamplesRemainReachableAndAcyclic()
        {
            // Staggered B(20,8) between A(0,0) and C(40,0) remains reachable vertically.
            var g1 = Rect("G1", root, Vector2.zero, Vector2.zero);
            var a = Button("A", g1, new Vector2(0, 0), new Vector2(10, 10));
            var b = Button("B", g1, new Vector2(20, 8), new Vector2(10, 10));
            Button("C", g1, new Vector2(40, 0), new Vector2(10, 10));
            var nav1 = new DirectionalFocusNavigation(g1);
            Assert.That(nav1.FindNext(a, MoveDirection.Up), Is.SameAs(b));

            // Near off-axis B(50,21) beats extremely distant aligned C(10000,0).
            var g2 = Rect("G2", root, Vector2.zero, Vector2.zero);
            var a2 = Button("A2", g2, new Vector2(0, 0), new Vector2(10, 10));
            var b2 = Button("B2", g2, new Vector2(50, 21), new Vector2(10, 10));
            Button("C2", g2, new Vector2(10000, 0), new Vector2(10, 10));
            Assert.That(new DirectionalFocusNavigation(g2).FindNext(a2, MoveDirection.Right), Is.SameAs(b2));

            // Wide-gap header bar [Back] <-> [Close] is NOT hijacked by lower body button.
            var g3 = Rect("G3", root, Vector2.zero, Vector2.zero);
            var back = Button("Back", g3, new Vector2(-400, 200), new Vector2(80, 50));
            var close = Button("Close", g3, new Vector2(400, 200), new Vector2(80, 50));
            Button("BodyItem", g3, new Vector2(-250, 120), new Vector2(100, 50));
            var nav3 = new DirectionalFocusNavigation(g3);
            Assert.That(nav3.FindNext(back, MoveDirection.Right), Is.SameAs(close));
            Assert.That(nav3.FindNext(close, MoveDirection.Left), Is.SameAs(back));

            // Footer [Cancel, Start] + corner Help does NOT trap Start <-> Cancel on wrap.
            var g4 = Rect("G4", root, Vector2.zero, Vector2.zero);
            Button("Cancel", g4, new Vector2(-200, -325), new Vector2(180, 80));
            var start = Button("Start", g4, new Vector2(0, -325), new Vector2(180, 80));
            var help = Button("Help", g4, new Vector2(350, -460), new Vector2(75, 75));
            Button("Exit", g4, new Vector2(350, 460), new Vector2(75, 75));
            Assert.That(new DirectionalFocusNavigation(g4, wrapAround: true).FindNext(start, MoveDirection.Right), Is.SameAs(help));

            // Zero-spacing ragged grid still wraps within its partial row.
            var g5 = Rect("G5", root, Vector2.zero, Vector2.zero);
            Button("T0", g5, new Vector2(0, 10), new Vector2(10, 10));
            Button("T1", g5, new Vector2(10, 10), new Vector2(10, 10));
            Button("T2", g5, new Vector2(20, 10), new Vector2(10, 10));
            var b0 = Button("B0", g5, new Vector2(0, 0), new Vector2(10, 10));
            var b1 = Button("B1", g5, new Vector2(10, 0), new Vector2(10, 10));
            Assert.That(new DirectionalFocusNavigation(g5, wrapAround: true).FindNext(b1, MoveDirection.Right), Is.SameAs(b0));

            // Reverse wrap consistency (35% beam match) & column preservation through wide mid banner.
            var g6 = Rect("G6", root, Vector2.zero, Vector2.zero);
            Button("X", g6, new Vector2(0, 9), new Vector2(10, 10));
            var a6 = Button("A6", g6, new Vector2(20, 0), new Vector2(10, 10));
            var b6 = Button("B6", g6, new Vector2(40, 0), new Vector2(10, 10));
            Button("D6", g6, new Vector2(20, 11), new Vector2(10, 10));
            Assert.That(new DirectionalFocusNavigation(g6, wrapAround: true).FindNext(b6, MoveDirection.Right), Is.SameAs(a6));

            var g7 = Rect("G7", root, Vector2.zero, Vector2.zero);
            var top0 = Button("Top0", g7, new Vector2(-200, 300), new Vector2(100, 50));
            Button("Top1", g7, new Vector2(0, 300), new Vector2(100, 50));
            var top2 = Button("Top2", g7, new Vector2(200, 300), new Vector2(100, 50));
            Button("WideMid", g7, new Vector2(0, 150), new Vector2(550, 50));
            var bot0 = Button("Bot0", g7, new Vector2(-200, 0), new Vector2(100, 50));
            var bot2 = Button("Bot2", g7, new Vector2(200, 0), new Vector2(100, 50));
            var nav7 = new DirectionalFocusNavigation(g7, wrapAround: true);
            Assert.That(nav7.FindNext(bot2, MoveDirection.Down), Is.SameAs(top2));
            Assert.That(nav7.FindNext(bot0, MoveDirection.Down), Is.SameAs(top0));

            // 20-degree rotated stacked cards step and wrap despite AABB inflation.
            var g8 = Rect("G8", root, Vector2.zero, Vector2.zero);
            var rot0 = Button("Rot0", g8, new Vector2(0, 75), new Vector2(300, 60));
            var rot1 = Button("Rot1", g8, new Vector2(0, 0), new Vector2(300, 60));
            var rot2 = Button("Rot2", g8, new Vector2(0, -75), new Vector2(300, 60));
            rot0.transform.localRotation = rot1.transform.localRotation = rot2.transform.localRotation = Quaternion.Euler(0, 0, 20f);
            var nav8 = new DirectionalFocusNavigation(g8, wrapAround: true);
            Assert.That(nav8.FindNext(rot0, MoveDirection.Down), Is.SameAs(rot1));
            Assert.That(nav8.FindNext(rot2, MoveDirection.Down), Is.SameAs(rot0));
        }

        [Test]
        public void SiblingScrollEdgeCasesRejectBehindAndMismatchedParallelWhileAllowingDiagonalAndGuardingMemoryDirection()
        {
            // Mismatched-height parallel ScrollRects (250 vs 600) must not leak vertically.
            var g1 = Rect("MismatchScrolls", root, Vector2.zero, Vector2.zero);
            var shortLeft = Scroll("ShortLeft", g1, new Vector2(-250, 275), new Vector2(300, 250));
            var tallRight = Scroll("TallRight", g1, new Vector2(100, 100), new Vector2(300, 600));
            var l0 = Button("L0", shortLeft.content, new Vector2(0, 75), new Vector2(200, 50));
            var l1 = Button("L1", shortLeft.content, new Vector2(0, -75), new Vector2(200, 50));
            Button("R_low", tallRight.content, new Vector2(0, -200), new Vector2(200, 50));
            Assert.That(new DirectionalFocusNavigation(g1, wrapAround: true).FindNext(l1, MoveDirection.Down), Is.SameAs(l0));

            // Sibling ScrollRect strictly behind origin must be rejected even if content overflows ahead.
            var g2 = Rect("BehindScroll", root, Vector2.zero, Vector2.zero);
            var scrollA = Scroll("ScrollA", g2, new Vector2(150, 50), new Vector2(100, 100));
            var scrollB = Scroll("ScrollB", g2, new Vector2(45, 50), new Vector2(90, 100));
            var a0 = Button("A0", scrollA.content, new Vector2(-35, 0), new Vector2(20, 20));
            Button("B_overflow", scrollB.content, new Vector2(110, 0), new Vector2(20, 20));
            Assert.That(new DirectionalFocusNavigation(g2).FindNext(a0, MoveDirection.Right), Is.Null);

            // Diagonally-offset sibling ScrollRect remains reachable.
            var g3 = Rect("DiagScroll", root, Vector2.zero, Vector2.zero);
            var diagA = Scroll("DiagA", g3, new Vector2(50, 50), new Vector2(100, 100));
            var diagB = Scroll("DiagB", g3, new Vector2(90, 160), new Vector2(100, 100));
            var da0 = Button("DA0", diagA.content, new Vector2(-35, 45), new Vector2(10, 10));
            var db0 = Button("DB0", diagB.content, new Vector2(35, -45), new Vector2(10, 10));
            Assert.That(new DirectionalFocusNavigation(g3).FindNext(da0, MoveDirection.Right), Is.SameAs(db0));

            // Remembered scroll focus behind origin must not reverse navigation direction.
            var g4 = Rect("MemDir", root, Vector2.zero, Vector2.zero);
            var fromBtn = Button("From", g4, new Vector2(90, 20), new Vector2(20, 20));
            var targetScroll = Scroll("TargetScroll", g4, new Vector2(70, 50), new Vector2(200, 120));
            var rightEntry = Button("RightEntry", targetScroll.content, new Vector2(45, -10), new Vector2(20, 20));
            var leftMem = Button("LeftMem", targetScroll.content, new Vector2(-45, 30), new Vector2(20, 20));
            var nav4 = new DirectionalFocusNavigation(g4);
            nav4.RecordMove(leftMem, fromBtn);
            Assert.That(nav4.FindNext(fromBtn, MoveDirection.Right), Is.SameAs(rightEntry));
        }

        [Test]
        public void WideRowsWrapAmongWideRowsWithoutSnappingToTinyCornerIcon()
        {
            // Mirrors POB ScrollRectSnapTests: narrow 32x32 left-edge button above 380px wide list rows.
            var corner = Button("Corner", root, new Vector2(16, 0), new Vector2(32, 32));
            var topRow = Button("TopRow", root, new Vector2(190, -50), new Vector2(380, 40));
            var bottomRow = Button("BottomRow", root, new Vector2(190, -150), new Vector2(380, 40));
            var nav = new DirectionalFocusNavigation(root, wrapAround: true);

            // Forward navigation still enters wide row from narrow corner and vice versa.
            Assert.That(nav.FindNext(corner, MoveDirection.Down), Is.SameAs(topRow));
            Assert.That(nav.FindNext(topRow, MoveDirection.Up), Is.SameAs(corner));
            // Wrapping from bottom of wide list stays on TopRow rather than jumping to the tiny corner button.
            Assert.That(nav.FindNext(bottomRow, MoveDirection.Down), Is.SameAs(topRow));

            // A centered narrow button aligned with the row's cross center remains in the wrap chain.
            var g2 = Rect("CenteredWrap", root, new Vector2(800, 0), Vector2.zero);
            var centeredTop = Button("CenteredTop", g2, new Vector2(190, 0), new Vector2(32, 32));
            var wideMid = Button("WideMid", g2, new Vector2(190, -50), new Vector2(380, 40));
            var wideBot = Button("WideBot", g2, new Vector2(190, -150), new Vector2(380, 40));
            var nav2 = new DirectionalFocusNavigation(g2, wrapAround: true);
            Assert.That(nav2.FindNext(wideBot, MoveDirection.Down), Is.SameAs(centeredTop));
            Assert.That(nav2.FindNext(centeredTop, MoveDirection.Down), Is.SameAs(wideMid));
        }

        private static RectTransform Rect(string name, Transform parent, Vector2 position, Vector2? size = null)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = Vector2.one * .5f;
            rect.sizeDelta = size ?? new Vector2(80, 32);
            rect.anchoredPosition = position;
            return rect;
        }

        private static Button Button(string name, Transform parent, Vector2 position, Vector2? size = null) =>
            Rect(name, parent, position, size).gameObject.AddComponent<Button>();

        private static ScrollRect Scroll(string name, Transform parent, Vector2 position, Vector2 size)
        {
            var view = Rect(name, parent, position, size).gameObject.AddComponent<ScrollRect>();
            view.viewport = (RectTransform)view.transform;
            view.content = Rect("Content", view.transform, Vector2.zero, size);
            return view;
        }
    }
}
