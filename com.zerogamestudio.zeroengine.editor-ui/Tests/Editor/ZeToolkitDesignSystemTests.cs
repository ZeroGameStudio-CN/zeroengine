using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;
using Object = UnityEngine.Object;

namespace ZeroEngine.EditorUI.Tests.Editor
{
    public sealed class ZeToolkitDesignSystemTests
    {
        private sealed class SampleRow
        {
            public string Name;
            public float SizeMb;
        }

        private sealed class TestSerializedAsset : ScriptableObject
        {
            public float threshold = 25f;
        }

        [TestCase(true)]
        [TestCase(false)]
        public void DesignSystemPalette_MeetsWcagAaContrastContract(bool isDark)
        {
            var pal = ZeTheme.GetPalette(isDark);

            AssertContrast(pal.TextPrimary, pal.Surface, 4.5f, "TextPrimary vs Surface");
            AssertContrast(pal.TextSecondary, pal.Surface, 4.5f, "TextSecondary vs Surface");
            AssertContrast(pal.TextMuted, pal.Surface, 4.5f, "TextMuted vs Surface");
            AssertContrast(pal.TextOnAccent, pal.Accent, 4.5f, "TextOnAccent vs Accent");
            AssertContrast(pal.TextOnAccent, pal.AccentHover, 4.5f, "TextOnAccent vs AccentHover");
            AssertContrast(pal.AccentText, pal.AccentSoft, 4.5f, "AccentText vs AccentSoft");
            AssertContrast(pal.Info, pal.InfoSoft, 4.5f, "Info vs InfoSoft");
            AssertContrast(pal.Success, pal.SuccessSoft, 4.5f, "Success vs SuccessSoft");
            AssertContrast(pal.Warning, pal.WarningSoft, 4.5f, "Warning vs WarningSoft");
            AssertContrast(pal.Danger, pal.DangerSoft, 4.5f, "Danger vs DangerSoft");
            AssertContrast(pal.TextMuted, pal.Active, 4.5f, "TextMuted vs Active");
            AssertContrast(pal.Inset, pal.Danger, 4.5f, "Inset vs Danger");
            AssertContrast(pal.AxisLine, pal.Active, 3.0f, "BorderStrong vs Active");
            AssertContrast(pal.AxisLine, pal.Surface, 3.0f, "BorderStrong vs Surface");
            AssertContrast(pal.AxisLine, pal.Chrome, 3.0f, "BorderStrong vs Chrome");
            AssertContrast(pal.Track, pal.Inset, 3.0f, "Track vs Inset");
            AssertContrast(pal.ThumbFill, pal.Track, 3.0f, "ThumbFill vs Track");
            AssertContrast(pal.ThumbBorder, pal.Track, 3.0f, "ThumbBorder vs Track");
            AssertTokensParity(isDark, pal);
        }

        private static void AssertTokensParity(bool isDark, ZeThemePalette p)
        {
            var pkg = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(ZeTheme.TokensSheetPath);
            string baseDir = pkg != null ? pkg.resolvedPath : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(ZeTheme.TokensSheetPath)))));
            string uss = File.ReadAllText(Path.Combine(baseDir, "Editor/Toolkit/Styles/ZeTokens.uss"));
            string ctrl = File.ReadAllText(Path.Combine(baseDir, "Editor/Toolkit/Styles/ZeControls.uss"));
            Assert.That(ctrl, Does.Contain(".ze-btn--primary:hover:focus"));
            Assert.That(ctrl, Does.Contain(".ze-table__row.unity-collection-view__item--selected"));
            Assert.That(ctrl, Does.Contain(".ze-root.ze-light .ze-btn--primary, .ze-root.ze-light .ze-btn--primary:hover { border-color: var(--ze-accent); }"));
            Assert.That(ctrl, Does.Contain(".unity-foldout__toggle .unity-toggle__input > .unity-toggle__checkmark"));
            int segStart = ctrl.IndexOf(".ze-root .ze-segmented__item {", StringComparison.Ordinal);
            int segEnd = ctrl.IndexOf("}", segStart, StringComparison.Ordinal);
            Assert.That(ctrl.Substring(segStart, segEnd - segStart), Does.Not.Contain("transition-duration"), "Segmented tabs must switch instantaneously without color ghosting.");
            int lightStart = uss.IndexOf(".ze-root.ze-light", StringComparison.Ordinal);
            string block = isDark ? uss.Substring(0, lightStart) : uss.Substring(lightStart);
            var pairs = new (string token, Color c)[]
            {
                ("bg-base", p.Base), ("bg-chrome", p.Chrome), ("bg-surface", p.Surface), ("bg-hover", p.Hover), ("bg-active", p.Active), ("bg-inset", p.Inset), ("bg-row-alt", p.RowAlt),
                ("border-frame", p.BorderFrame), ("border-subtle", p.GridLine), ("border-strong", p.AxisLine),
                ("text-primary", p.TextPrimary), ("text-secondary", p.TextSecondary), ("text-muted", p.TextMuted), ("text-on-accent", p.TextOnAccent),
                ("accent", p.Accent), ("accent-hover", p.AccentHover), ("accent-pressed", p.AccentPressed), ("accent-soft", p.AccentSoft), ("accent-text", p.AccentText), ("focus-ring", p.FocusRing),
                ("info", p.Info), ("info-soft", p.InfoSoft), ("success", p.Success), ("success-soft", p.SuccessSoft), ("warning", p.Warning), ("warning-soft", p.WarningSoft), ("danger", p.Danger), ("danger-soft", p.DangerSoft),
                ("cat-general", p.CatGeneral), ("cat-timing", p.CatTiming), ("cat-motion", p.CatMotion), ("cat-media", p.CatMedia), ("cat-resource", p.CatResource), ("cat-combat", p.CatCombat),
                ("track-bg", p.Track), ("thumb-bg", p.ThumbFill), ("thumb-border", p.ThumbBorder)
            };
            foreach (var (token, c) in pairs)
            {
                Color32 b = c;
                string expected = $"--ze-{token}: rgb({b.r}, {b.g}, {b.b});";
                Assert.That(block, Does.Contain(expected), $"Token mismatch ({(isDark ? "Dark" : "Light")}): {expected}");
            }
        }

        [Test]
        public void Stylesheets_AreAvailableAndAttachHandlesPreExistingClassAndLockedPreview()
        {
            Assert.That(ZeTheme.AreStylesheetsAvailable(), Is.True, "All three Design System USS assets must load.");

            // Pre-existing .ze-root (e.g. from UXML) must still attach stylesheets and preserve overrides
            var root = new VisualElement();
            root.AddToClassList(ZeTheme.RootClass);
            ZeTheme.Attach(root, isDarkOverride: true);
            Assert.That(root.styleSheets.count, Is.EqualTo(3));
            Assert.That(root.ClassListContains(ZeTheme.DarkClass), Is.True);

            // Re-attach without override preserves previous explicit theme override
            ZeTheme.Attach(root);
            Assert.That(root.styleSheets.count, Is.EqualTo(3));
            Assert.That(root.ClassListContains(ZeTheme.DarkClass), Is.True);

            // Explicit Light switch + locked width survives subsequent Attach
            ZeTheme.SetThemeOverride(root, false);
            ZeTheme.SetLockedWidth(root, 380f);
            ZeTheme.Attach(root);
            Assert.That(root.ClassListContains(ZeTheme.LightClass), Is.True);
            Assert.That(root.ClassListContains(ZeTheme.NarrowClass), Is.True);
            Assert.That(ZeTheme.IsLight(root), Is.True);
        }

        [TestCase(float.NaN, ZeBreakpoint.Medium)]
        [TestCase(0f, ZeBreakpoint.Medium)]
        [TestCase(320f, ZeBreakpoint.Narrow)]
        [TestCase(439f, ZeBreakpoint.Narrow)]
        [TestCase(440f, ZeBreakpoint.Medium)]
        [TestCase(719f, ZeBreakpoint.Medium)]
        [TestCase(720f, ZeBreakpoint.Wide)]
        [TestCase(1280f, ZeBreakpoint.Wide)]
        public void Breakpoint_ResolvesAndAppliesExpectedClasses(float width, ZeBreakpoint expected)
        {
            var root = new VisualElement();
            var actual = ZeTheme.ApplyWidth(root, width);
            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(root.ClassListContains(ZeTheme.NarrowClass), Is.EqualTo(expected == ZeBreakpoint.Narrow));
            Assert.That(root.ClassListContains(ZeTheme.MediumClass), Is.EqualTo(expected == ZeBreakpoint.Medium));
            Assert.That(root.ClassListContains(ZeTheme.WideClass), Is.EqualTo(expected == ZeBreakpoint.Wide));
        }

        [Test]
        public void ContainerScopedResponsiveness_StacksInnerNarrowPaneInsideWideWindow()
        {
            var root = new VisualElement();
            ZeTheme.Attach(root, isDarkOverride: true);
            ZeTheme.ApplyWidth(root, 1280f); // Outer window is Wide
            Assert.That(root.ClassListContains(ZeTheme.WideClass), Is.True);

            var shell = new ZeWindowShell("Split Test");
            var (_, main) = shell.EnableSplitBody();
            root.Add(shell);

            // Split pane < 600px stacks vertically even though root is Wide
            Assert.That(ZeTheme.ApplyContainerWidth(shell.SplitContainer, 580f), Is.True);
            Assert.That(shell.SplitContainer.ClassListContains("ze-split--stacked"), Is.True);
            Assert.That(ZeTheme.ApplyContainerWidth(shell.SplitContainer, 720f), Is.False);
            Assert.That(shell.SplitContainer.ClassListContains("ze-split--stacked"), Is.False);

            // A 300px field embedded inside a Wide window still stacks cleanly on its own width
            var slider = new ZeMeterSlider("Damage", 0f, 100f, 50f);
            main.Add(slider);
            Assert.That(ZeTheme.ApplyContainerWidth(slider, 300f), Is.True);
            Assert.That(slider.ClassListContains("ze-field--stacked"), Is.True);
            Assert.That(ZeTheme.ApplyContainerWidth(slider, 360f), Is.False);
            Assert.That(slider.ClassListContains("ze-field--stacked"), Is.False);

            // Range slider requires wider inline width (380px threshold)
            var range = new ZeRangeSlider("Crit", 0f, 100f, new Vector2(10f, 40f));
            Assert.That(ZeTheme.ApplyContainerWidth(range, 350f), Is.True);
            Assert.That(ZeTheme.ApplyContainerWidth(range, 400f), Is.False);

            // Diff card stacks based on its own width (< 380px)
            var diff = new ZeDiffCard("HP", "10", "20");
            Assert.That(ZeTheme.ApplyContainerWidth(diff, 340f), Is.True);
            Assert.That(diff.ClassListContains("ze-diff--stacked"), Is.True);
        }

        [Test]
        public void EditTransactionContract_RecordsSingleUndoStepPerDragAndRestoresOnCancel()
        {
            var asset = ScriptableObject.CreateInstance<TestSerializedAsset>();
            try
            {
                asset.threshold = 25f;
                using var so = new SerializedObject(asset);
                var prop = so.FindProperty("threshold");

                var slider = new ZeMeterSlider("Threshold", 0f, 100f, prop.floatValue, "%");
                int startedCount = 0;
                int changedCount = 0;
                int committedCount = 0;
                int cancelledCount = 0;
                int undoGroup = -1;

                slider.EditStarted += _ =>
                {
                    startedCount++;
                    Undo.IncrementCurrentGroup();
                    undoGroup = Undo.GetCurrentGroup();
                    Undo.SetCurrentGroupName("Drag Threshold");
                };
                slider.ValueChanged += v =>
                {
                    changedCount++;
                    so.Update();
                    prop.floatValue = v;
                    so.ApplyModifiedProperties();
                };
                slider.ValueCommitted += v =>
                {
                    committedCount++;
                    so.Update();
                    prop.floatValue = v;
                    so.ApplyModifiedProperties();
                    Undo.CollapseUndoOperations(undoGroup);
                };
                slider.EditCancelled += v =>
                {
                    cancelledCount++;
                    so.Update();
                    prop.floatValue = v;
                    so.ApplyModifiedProperties();
                };

                // Simulate a 5-frame drag -> 1 single commit -> 1 single Undo step
                slider.BeginExternalDrag();
                slider.UpdateExternalDrag(30f);
                slider.UpdateExternalDrag(45f);
                slider.UpdateExternalDrag(60f);
                slider.UpdateExternalDrag(75f);
                slider.EndExternalDrag();

                Assert.That(startedCount, Is.EqualTo(1));
                Assert.That(changedCount, Is.EqualTo(4));
                Assert.That(committedCount, Is.EqualTo(1));
                Assert.That(cancelledCount, Is.EqualTo(0));
                Assert.That(asset.threshold, Is.EqualTo(75f).Within(0.001f));

                // Single Undo reverts entire multi-frame drag cleanly to 25
                Undo.PerformUndo();
                so.Update();
                Assert.That(asset.threshold, Is.EqualTo(25f).Within(0.001f));

                // Single Redo restores 75
                Undo.PerformRedo();
                so.Update();
                Assert.That(asset.threshold, Is.EqualTo(75f).Within(0.001f));

                // Silent sync emits zero events
                int preChanged = changedCount;
                slider.SetValueWithoutNotify(40f);
                Assert.That(changedCount, Is.EqualTo(preChanged));
                Assert.That(slider.Value, Is.EqualTo(40f));

                // Simulate drag + Escape cancel -> restores 40, emits EditCancelled, NOT ValueCommitted
                slider.BeginExternalDrag();
                slider.UpdateExternalDrag(90f);
                Assert.That(slider.IsEditing, Is.True);
                Assert.That(slider.CancelActiveDrag(), Is.True);
                Assert.That(slider.IsEditing, Is.False);
                Assert.That(slider.Value, Is.EqualTo(40f));
                Assert.That(committedCount, Is.EqualTo(1));
                Assert.That(cancelledCount, Is.EqualTo(1));
            }
            finally
            {
                Undo.ClearUndo(asset);
                Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void WindowShell_SupportsHeaderToolbarSplitAndFooter()
        {
            var shell = new ZeWindowShell("Test Studio", "Subtitle", ZeIconType.Sliders);
            shell.SetBadge("v2.0", ZeTone.Accent);
            shell.AddToolbarElement(new Label("Tool"));
            shell.AddFooterAction(ZeTheme.CreateButton("Save", null, ZeButtonVariant.Primary));
            shell.FooterStatus = "Ready";

            Assert.That(shell.Title, Is.EqualTo("Test Studio"));
            Assert.That(shell.Subtitle, Is.EqualTo("Subtitle"));
            Assert.That(shell.Toolbar.style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(shell.FooterActions.childCount, Is.EqualTo(1));

            var (sidebar, main) = shell.EnableSplitBody();
            Assert.That(sidebar, Is.Not.Null);
            Assert.That(main, Is.Not.Null);
            Assert.That(shell.EnableSplitBody().Sidebar, Is.SameAs(sidebar));

            var viewportShell = new ZeWindowShell("Viewport Studio");
            var viewport = viewportShell.EnableViewportBody();
            Assert.That(viewport, Is.Not.Null);
            Assert.That(viewportShell.ViewportContainer, Is.SameAs(viewport));
            Assert.That(viewportShell.EnableViewportBody(), Is.SameAs(viewport));
            Assert.That(viewportShell.Q<ScrollView>(className: "ze-shell__scroll").style.display.value, Is.EqualTo(DisplayStyle.None));

            int executed = 0;
            var readOnlyAction = new EditorWorkspaceAction(
                new GUIContent("Inspect"),
                () => executed++,
                EditorWorkspaceActionSafety.ReadOnly);
            Assert.That(EditorWorkspaceActionExecutor.Execute(readOnlyAction), Is.True);
            Assert.That(executed, Is.EqualTo(1));

            var disabledAction = new EditorWorkspaceAction(
                new GUIContent("Disabled"),
                () => executed++,
                EditorWorkspaceActionSafety.ReadOnly,
                enabled: false);
            Assert.That(EditorWorkspaceActionExecutor.Execute(disabledAction), Is.False);
            Assert.That(executed, Is.EqualTo(1));

            var unsafeWrite = new EditorWorkspaceAction(
                new GUIContent("Write"),
                () => executed++,
                EditorWorkspaceActionSafety.ProjectWrite,
                confirmation: string.Empty);
            Assert.Throws<InvalidOperationException>(() => EditorWorkspaceActionExecutor.Execute(unsafeWrite));

            // Binary compatibility lock: 4-parameter EditorWorkspacePanelContext ctor must exist verbatim.
            var legacyCtor = typeof(EditorWorkspacePanelContext).GetConstructor(new[]
            {
                typeof(EditorWindow),
                typeof(string),
                typeof(string),
                typeof(Func<EditorWorkspaceAction, GUILayoutOption[], bool>)
            });
            Assert.That(legacyCtor, Is.Not.Null, "Legacy 4-parameter EditorWorkspacePanelContext constructor must remain binary-compatible.");
        }

        [Test]
        public void SearchBar_TracksQueryMatchCountAndFilterChips()
        {
            var search = new ZeSearchBar("Filter...");
            string observedQuery = null;
            string toggledChip = null;
            bool toggledState = false;

            search.QueryChanged += q => observedQuery = q;
            search.FilterChipToggled += (k, v) => { toggledChip = k; toggledState = v; };
            search.AddFilterChip("changed", "只看已改");

            search.Value = "skill";
            Assert.That(observedQuery, Is.EqualTo("skill"));

            search.SetMatchCount(3, 12);
            search.SetFilterChipActive("changed", true);
            Assert.That(search.IsFilterChipActive("changed"), Is.True);
            Assert.That(toggledChip, Is.EqualTo("changed"));
            Assert.That(toggledState, Is.True);

            search.SetValueWithoutNotify("silent");
            Assert.That(search.Value, Is.EqualTo("silent"));
            Assert.That(observedQuery, Is.EqualTo("skill"));
        }

        [Test]
        public void SectionCard_TogglesExpansionAndTracksCount()
        {
            var card = new ZeSectionCard("Combat", ZeCategory.Combat, ZeIconType.Layers, expanded: true);
            bool? lastExpanded = null;
            card.ExpandedChanged += v => lastExpanded = v;

            card.Add(new Label("Field"));
            Assert.That(card.contentContainer.childCount, Is.EqualTo(1));

            card.Expanded = false;
            Assert.That(lastExpanded, Is.False);
            Assert.That(card.ClassListContains("ze-section--collapsed"), Is.True);

            card.SetCount(4, ZeTone.Warning);
            card.Expanded = true;
            Assert.That(lastExpanded, Is.True);
            Assert.That(card.ClassListContains("ze-section--collapsed"), Is.False);
        }

        [Test]
        public void SegmentedControl_SwitchesBetweenPillsAndDropdownResponsively()
        {
            var seg = new ZeSegmentedControl(new[] { "Soft", "Rim", "Spot", "Area" }, initialIndex: 1, label: "Mode", minWidthPerOption: 60f);
            int lastSelected = -1;
            seg.SelectionChanged += i => lastSelected = i;

            Assert.That(seg.SelectedOption, Is.EqualTo("Rim"));
            Assert.That(seg.UpdateResponsiveMode(320f), Is.False);
            Assert.That(seg.IsUsingDropdownFallback, Is.False);

            Assert.That(seg.UpdateResponsiveMode(180f), Is.True);
            Assert.That(seg.IsUsingDropdownFallback, Is.True);

            seg.SelectedIndex = 2;
            Assert.That(lastSelected, Is.EqualTo(2));
            Assert.That(seg.SelectedOption, Is.EqualTo("Spot"));
        }

        [Test]
        public void MeterSlider_AllowsUnclampedExactNumericInputAndHandlesWholeNumbers()
        {
            var slider = new ZeMeterSlider("Power", 0f, 10f, 2.5f, "m", wholeNumbers: false, clampNumericInput: false);
            float observed = -1f;
            slider.ValueChanged += v => observed = v;

            slider.Value = 25f;
            Assert.That(slider.Value, Is.EqualTo(25f));
            Assert.That(observed, Is.EqualTo(25f));

            var intSlider = new ZeMeterSlider("Stacks", 0f, 10f, 2.6f, wholeNumbers: true, clampNumericInput: true);
            Assert.That(intSlider.Value, Is.EqualTo(3f));
            intSlider.Value = 99f;
            Assert.That(intSlider.Value, Is.EqualTo(10f));
        }

        [Test]
        public void RangeSlider_EnforcesOrderedInterval()
        {
            var range = new ZeRangeSlider("Angle", 0f, 100f, new Vector2(60f, 20f));
            Assert.That(range.Value, Is.EqualTo(new Vector2(20f, 60f)));

            Vector2 observed = Vector2.zero;
            range.ValueChanged += v => observed = v;
            range.Value = new Vector2(80f, 15f);
            Assert.That(observed, Is.EqualTo(new Vector2(15f, 80f)));
        }

        [Test]
        public void Pad2D_PreservesIsotropicSpatialAnglesOnWideCanvas()
        {
            var pad = new ZePad2D("Aim", new Vector2(-2f, -2f), new Vector2(2f, 2f), new Vector2(0.45f, 0.30f), "m", preserveAspectRatio: true);
            var wideCanvas = new Rect(0f, 0f, 700f, 152f);

            Rect plot = pad.ResolvePlotRect(wideCanvas);
            Assert.That(plot.width, Is.EqualTo(plot.height).Within(0.01f), "Equal X/Y domain spans must plot as 1:1 square.");

            Vector2 originPx = pad.ValueToPixel(Vector2.zero, wideCanvas);
            Vector2 cursorPx = pad.ValueToPixel(new Vector2(0.45f, 0.30f), wideCanvas);
            Vector2 screenDelta = new Vector2(cursorPx.x - originPx.x, originPx.y - cursorPx.y);
            float renderedAngleDeg = Mathf.Atan2(screenDelta.y, screenDelta.x) * Mathf.Rad2Deg;
            float trueAngleDeg = Mathf.Atan2(0.30f, 0.45f) * Mathf.Rad2Deg;
            Assert.That(renderedAngleDeg, Is.EqualTo(trueAngleDeg).Within(0.1f));

            // Round-trip pixel -> value matches accurately
            Vector2 roundTrip = pad.PixelToValue(cursorPx, wideCanvas);
            Assert.That(roundTrip.x, Is.EqualTo(0.45f).Within(0.001f));
            Assert.That(roundTrip.y, Is.EqualTo(0.30f).Within(0.001f));
        }

        [Test]
        public void DiffCard_UsesSymmetricTypographyForLongTextComparison()
        {
            var shortCard = new ZeDiffCard("Threshold", "0.15", "0.25", "Skill_4", "+0.10", ZeTone.Accent);
            Assert.That(shortCard.Q<Foldout>(), Is.Null);
            Assert.That(shortCard.Query<Label>(className: "ze-diff__cell-value").ToList().Count, Is.EqualTo(2));

            var longCard = new ZeDiffCard("Notes", "Short note", new string('A', 60));
            Assert.That(longCard.Q<Foldout>(), Is.Not.Null);
            Assert.That(longCard.Query<Label>(className: "ze-diff__cell-value--text").ToList().Count, Is.EqualTo(2));
        }

        [Test]
        public void VirtualTable_SortsDeterministicallyAndShowsEmptyState()
        {
            var columns = new[]
            {
                new ZeTableColumn<SampleRow>("name", "Name", r => r.Name),
                new ZeTableColumn<SampleRow>("size", "Size", r => r.SizeMb.ToString("0.0"), comparer: (a, b) => a.SizeMb.CompareTo(b.SizeMb))
            };
            var table = new ZeVirtualTable<SampleRow>(columns);
            table.SetItems(new[]
            {
                new SampleRow { Name = "B", SizeMb = 12f },
                new SampleRow { Name = "A", SizeMb = 3f },
                new SampleRow { Name = "C", SizeMb = 25f },
            });

            table.SortBy(1, descending: true);
            Assert.That(table.DisplayedItems.Select(r => r.Name).ToArray(), Is.EqualTo(new[] { "C", "B", "A" }));

            table.SortBy(0, descending: false);
            Assert.That(table.DisplayedItems.Select(r => r.Name).ToArray(), Is.EqualTo(new[] { "A", "B", "C" }));

            table.SetItems(new List<SampleRow>());
            Assert.That(table.DisplayedItems.Count, Is.EqualTo(0));
            Assert.That(table.Q<ZeEmptyState>().style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void TypePickerFilter_RanksExactPrefixAliasAndCategoryAccurately()
        {
            var options = new[]
            {
                new ZePickerOption("DamageOnHitboxActionData", "碰撞箱动作伤害", "DamageOnHitboxActionData", "战斗", "hitbox damage"),
                new ZePickerOption("AfterImageData", "残影特效", "AfterImageData", "表现", "trail vfx"),
                new ZePickerOption("AttackMovementData", "攻击位移", "AttackMovementData", "运动", "dash move"),
                new ZePickerOption("ParryData", "弹反判定", "ParryData", "战斗", "deflect counter"),
            };

            var byAlias = ZeTypePickerPopup.FilterOptions(options, "残影");
            Assert.That(byAlias.Select(o => o.Id).ToArray(), Is.EqualTo(new[] { "AfterImageData" }));

            var bySubseq = ZeTypePickerPopup.FilterOptions(options, "amd");
            Assert.That(bySubseq.Count, Is.GreaterThanOrEqualTo(1));
            Assert.That(bySubseq[0].Id, Is.EqualTo("AttackMovementData"));

            var byCat = ZeTypePickerPopup.FilterOptions(options, "damage", "战斗");
            Assert.That(byCat.Select(o => o.Id).ToArray(), Is.EqualTo(new[] { "DamageOnHitboxActionData" }));

            Assert.That(ZeTypePickerPopup.FilterOptions(options, "damage", "表现"), Is.Empty);
        }

        [Test]
        public void GalleryWindow_MountsCleanlyAndHasZeroHorizontalOverflowAt380px()
        {
            var window = ScriptableObject.CreateInstance<ZeDesignSystemGalleryWindow>();
            try
            {
                var host = new VisualElement();
                window.BuildGallery(host, darkTheme: true, viewportIndex: 0);
                Assert.That(host.Q<ZeWindowShell>(), Is.Not.Null);
                Assert.That(host.Q<ZeSearchBar>(), Is.Not.Null);
                Assert.That(host.Q<ZeMeterSlider>(), Is.Not.Null);
                Assert.That(host.Q<ZeRangeSlider>(), Is.Not.Null);
                Assert.That(host.Q<ZePad2D>(), Is.Not.Null);
                Assert.That(host.Q<ZeDiffCard>(), Is.Not.Null);
                Assert.That(host.Q<ZeNoticeBanner>(), Is.Not.Null);
                Assert.That(host.Q<ZeEmptyState>(), Is.Not.Null);

                window.BuildGallery(host, darkTheme: false, viewportIndex: 1);
                Assert.That(host.ClassListContains(ZeTheme.LightClass), Is.True);
                Assert.That(host.ClassListContains(ZeTheme.NarrowClass), Is.True);

                string captureDir = Environment.GetEnvironmentVariable("ZE_GALLERY_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captureDir) && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                {
                    Directory.CreateDirectory(captureDir);
                    CaptureGallerySnapshot(window, Path.Combine(captureDir, "ze-ds-dark-wide.png"), 820, 1320, dark: true, viewportIndex: 3, verifyNoHorizontalOverflow: true);
                    CaptureGallerySnapshot(window, Path.Combine(captureDir, "ze-ds-light-wide.png"), 820, 1320, dark: false, viewportIndex: 3, verifyNoHorizontalOverflow: true);
                    CaptureGallerySnapshot(window, Path.Combine(captureDir, "ze-ds-dark-narrow.png"), 380, 980, dark: true, viewportIndex: 1, verifyNoHorizontalOverflow: true);
                }
            }
            finally
            {
                Object.DestroyImmediate(window);
            }
        }

        private static void CaptureGallerySnapshot(
            ZeDesignSystemGalleryWindow window,
            string outputPath,
            int width,
            int height,
            bool dark,
            int viewportIndex,
            bool verifyNoHorizontalOverflow)
        {
            const BindingFlags anyStatic = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
            const BindingFlags anyInstance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

            var panelType = typeof(VisualElement).Assembly.GetType("UnityEngine.UIElements.Panel", true);
            var createPanel = panelType.GetMethod("CreateEditorPanel", anyStatic);
            Assert.That(createPanel, Is.Not.Null);

            using var panel = (IDisposable)createPanel.Invoke(null, new object[] { window });
            var ipanel = (IPanel)panel;
            var tree = ipanel.visualTree;

            var editorUtil = typeof(EditorWindow).Assembly.GetType("UnityEditor.UIElements.UIElementsEditorUtility", true);
            if (dark)
            {
                editorUtil.GetMethod("AddDefaultEditorStyleSheets", anyStatic)?.Invoke(null, new object[] { tree });
            }
            else
            {
                var lightSheet = editorUtil.GetMethod("GetCommonLightStyleSheet", anyStatic)?.Invoke(null, null) as StyleSheet;
                if (lightSheet != null) tree.styleSheets.Add(lightSheet);
            }

            tree.style.width = width;
            tree.style.height = height;

            var host = new VisualElement();
            host.style.flexGrow = 1;
            host.style.width = width;
            host.style.height = height;
            window.BuildGallery(host, darkTheme: dark, viewportIndex: viewportIndex);
            tree.Add(host);

            var validate = panel.GetType().GetMethods(anyInstance).First(m => m.Name == "ValidateLayout" && m.GetParameters().Length == 0);
            var repaint = panel.GetType().GetMethods(anyInstance).First(m => m.Name == "Repaint");
            var render = panel.GetType().GetMethod("Render", anyInstance, null, Type.EmptyTypes, null);

            var rt = RenderTexture.GetTemporary(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            var prevRt = RenderTexture.active;
            var prevCam = Camera.current;
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
            try
            {
                Camera.SetupCurrent(null);
                RenderTexture.active = rt;
                GL.Viewport(new Rect(0, 0, width, height));
                GL.PushMatrix();
                try
                {
                    GL.LoadPixelMatrix(0, width, height, 0);
                    Color bg = ZeTheme.GetPalette(dark).Base;
                    for (int i = 0; i < 6; i++)
                    {
                        GL.Clear(true, true, bg);
                        validate.Invoke(panel, null);
                        if (repaint.GetParameters().Length == 0) repaint.Invoke(panel, null);
                        else repaint.Invoke(panel, new object[] { new Event { type = EventType.Repaint, mousePosition = new Vector2(-500, -500) } });
                        render?.Invoke(panel, null);
                    }
                }
                finally { GL.PopMatrix(); }

                if (verifyNoHorizontalOverflow)
                {
                    var shellScroll = host.Q<ScrollView>(className: "ze-shell__scroll");
                    Assert.That(shellScroll, Is.Not.Null);
                    float contentW = shellScroll.contentContainer.worldBound.width;
                    float viewportW = shellScroll.contentViewport.worldBound.width;
                    Assert.That(contentW, Is.LessThanOrEqualTo(viewportW + 1.5f),
                        $"Horizontal overflow detected at {width}px: content={contentW:0.0} > viewport={viewportW:0.0}");

                    foreach (var btn in host.Query<Button>().ToList())
                    {
                        if (btn.resolvedStyle.display == DisplayStyle.None || btn.worldBound.width <= 0.5f) continue;
                        Assert.That(btn.worldBound.xMax, Is.LessThanOrEqualTo(width + 1.5f),
                            $"Button '{btn.text}' clips right edge at {width}px: xMax={btn.worldBound.xMax:0.0}");
                    }
                }

                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                Assert.That(tex.GetPixels32().Distinct().Take(18).Count(), Is.GreaterThanOrEqualTo(18), "Rendered frame must not be blank: " + outputPath);
                File.WriteAllBytes(outputPath, tex.EncodeToPNG());
            }
            finally
            {
                Camera.SetupCurrent(prevCam);
                RenderTexture.active = prevRt;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(tex);
            }
        }

        [Test]
        public void TypePickerPopup_FlexStylesPreventListViewFromCrushingHeaderOrFooter()
        {
            var options = new System.Collections.Generic.List<ZePickerOption>();
            for (int i = 0; i < 120; i++)
            {
                string cat = (i % 3) switch { 0 => "Trigger", 1 => "Condition", _ => "Effect" };
                ZeTone tone = (i % 3) switch { 0 => ZeTone.Info, 1 => ZeTone.Warning, _ => ZeTone.Success };
                options.Add(new ZePickerOption($"opt-{i}", $"Option {i}", $"OptionClass{i}", cat, $"kw{i}", tone, description: $"Detailed context description {i}"));
            }

            var popup = ZeTypePickerPopup.OpenDropdown(new Rect(100, 100, 440, 24), options, _ => { }, "Search...", 440f, 460f);
            try
            {
                var top = popup.rootVisualElement.Q(className: "ze-picker__top");
                var tabs = popup.rootVisualElement.Q(className: "ze-picker__tabs");
                var list = popup.rootVisualElement.Q<ListView>(className: "ze-picker__list");
                var detail = popup.rootVisualElement.Q(className: "ze-picker__detail");
                var footer = popup.rootVisualElement.Q(className: "ze-picker__footer");

                Assert.That(top, Is.Not.Null);
                Assert.That(tabs, Is.Not.Null);
                Assert.That(list, Is.Not.Null);
                Assert.That(detail, Is.Not.Null);
                Assert.That(footer, Is.Not.Null);
                Assert.That(top.style.flexShrink.value, Is.EqualTo(0f));
                Assert.That(tabs.style.flexShrink.value, Is.EqualTo(0f));
                Assert.That(detail.style.flexShrink.value, Is.EqualTo(0f));
                Assert.That(footer.style.flexShrink.value, Is.EqualTo(0f));
                Assert.That(list.style.flexGrow.value, Is.EqualTo(1f));
                Assert.That(list.style.flexBasis.value.value, Is.EqualTo(0f));
            }
            finally
            {
                popup.Close();
            }
        }

        [Test]
        public void TypePickerCopy_DeduplicatesIdenticalTitlesAndSplitsLegacyDescription()
        {
            var dup = new ZePickerOption("id1", "Sealed Demon Blade", "Sealed Demon Blade", "资源与机制");
            ZeTypePickerPopup.ResolveCopy(dup, out string p1, out string s1, out string d1);
            Assert.That(p1, Is.EqualTo("Sealed Demon Blade"));
            Assert.That(s1, Is.EqualTo(string.Empty));
            Assert.That(d1, Is.EqualTo("Sealed Demon Blade · 资源与机制"));

            var legacy = new ZePickerOption("id2", "Break 事件", "BreakTrigger · 破韧时触发", "Trigger");
            ZeTypePickerPopup.ResolveCopy(legacy, out string p2, out string s2, out string d2);
            Assert.That(p2, Is.EqualTo("Break 事件"));
            Assert.That(s2, Is.EqualTo("BreakTrigger"));
            Assert.That(d2, Is.EqualTo("BreakTrigger · 破韧时触发"));

            var structured = new ZePickerOption("id3", "Buff 条件", "BuffCondition", "Condition", description: "检查目标是否拥有指定 Buff");
            ZeTypePickerPopup.ResolveCopy(structured, out string p3, out string s3, out string d3);
            Assert.That(p3, Is.EqualTo("Buff 条件"));
            Assert.That(s3, Is.EqualTo("BuffCondition"));
            Assert.That(d3, Is.EqualTo("BuffCondition · 检查目标是否拥有指定 Buff"));
        }

        private static void AssertContrast(Color foreground, Color background, float minimum, string label)
        {
            float l1 = RelativeLuminance(foreground);
            float l2 = RelativeLuminance(background);
            float contrast = (Mathf.Max(l1, l2) + 0.05f) / (Mathf.Min(l1, l2) + 0.05f);
            Assert.That(contrast, Is.GreaterThanOrEqualTo(minimum), $"{label} contrast={contrast:0.00} < {minimum:0.0}");
        }

        private static float RelativeLuminance(Color c) =>
            0.2126f * Linearize(c.r) + 0.7152f * Linearize(c.g) + 0.0722f * Linearize(c.b);

        private static float Linearize(float ch) =>
            ch <= 0.04045f ? ch / 12.92f : Mathf.Pow((ch + 0.055f) / 1.055f, 2.4f);
    }
}
