using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class ConfigFormPresentationTests
    {
        private sealed class OverviewProbe : ScriptableObject
        {
            public ScriptableObject related;
            public ScriptableObject[] peers;
            public string unrelated = string.Empty;
        }

        [Test]
        public void OverviewTracksTheActualDraftReferencesWithoutWritingTheAsset()
        {
            var owner=ScriptableObject.CreateInstance<OverviewProbe>();
            var a=ScriptableObject.CreateInstance<OverviewProbe>();
            var b=ScriptableObject.CreateInstance<OverviewProbe>();
            var layout=ScriptableObject.CreateInstance<ConfigFormLayout>();
            try
            {
                owner.name="OverviewProbe"; a.name="ActionA"; b.name="ActionB";
                owner.related=a; owner.peers=new ScriptableObject[]{b,null,a};
                var group=new ConfigFormGroup();
                var first=new ConfigFormSlot{path="related",label="Action",linkInSummary=true};
                group.fields.Add(first.Copy());
                group.fields.Add(new ConfigFormSlot{path="peers",label="Abilities",linkInSummary=true});
                layout.groups.Add(group);
                var view=new InspectorAssetOverview();
                using var data=new SerializedObject(owner);
                using var prop=data.FindProperty("related");
                using var list=data.FindProperty("peers");
                using var key=data.FindProperty("unrelated");
                Assert.That(InspectorAssetPresentation.CanLink(list,typeof(OverviewProbe).GetField("peers")),Is.True);
                Assert.That(InspectorAssetPresentation.CanLink(key,typeof(OverviewProbe).GetField("unrelated")),Is.False);
                view.Read(data,owner,layout);
                Assert.That(view.Title,Is.EqualTo(ObjectNames.NicifyVariableName(owner.name)));
                Assert.That(view.Links.Count,Is.EqualTo(3));
                Assert.That(view.Links[0].Target,Is.SameAs(a));
                Assert.That(view.Links[1].Target,Is.SameAs(b));
                Assert.That(view.Links[2].Role.text,Is.EqualTo("Abilities 3"));
                prop.objectReferenceValue=b;
                view.Read(data,owner,layout);
                Assert.That(view.Links[0].Target,Is.SameAs(b));
                Assert.That(owner.related,Is.SameAs(a));
                data.Update();
                view.Read(data,owner,layout);
                Assert.That(view.Links[0].Target,Is.SameAs(a));
                using var mixed=new SerializedObject(new Object[]{owner,b});
                view.Read(mixed,owner,layout);
                Assert.That(view.Links,Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(layout); Object.DestroyImmediate(owner);
                Object.DestroyImmediate(a); Object.DestroyImmediate(b);
            }
        }

        [Test]
        public void OlderLayoutsDoNotInventLinksAndProvidersAreRestrictedToTheirRegisteredType()
        {
            var asset=ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            var other=ScriptableObject.CreateInstance<LinkCaptionProbe>();
            var layout=ScriptableObject.CreateInstance<ConfigFormLayout>();
            try
            {
                asset.name="Studio Lighting";
                var source=new ConfigFormSlot{path="anything"};
                Assert.That(source.Copy().linkInSummary,Is.False);
                InspectorAssetPresentation.RegisterCaption<LinkCaptionProbe>(o=>new InspectorAssetCaption(o.name+" title","Catalog"));
                other.name="Sample";
                using var data=new SerializedObject(asset);
                var view=new InspectorAssetOverview();
                view.Read(data,asset,layout);
                Assert.That(view.HasCaption,Is.False);
                Assert.That(view.Links,Is.Empty);
                using var linked=new SerializedObject(other);
                view.Read(linked,other,layout);
                Assert.That(view.Title,Is.EqualTo("Sample title"));
                Assert.That(view.Caption.Context,Is.EqualTo("Catalog"));
            }
            finally { Object.DestroyImmediate(asset); Object.DestroyImmediate(other); Object.DestroyImmediate(layout); }
        }

        private sealed class LinkCaptionProbe : ScriptableObject { }

        [Test]
        public void ShortRowsKeepWideDrawersAndLongLabelsOnTheirOwnLine()
        {
            var number=typeof(ConfigFormsTestConfiguration).GetField("cooldown");
            var toggle=typeof(ConfigFormsTestConfiguration).GetField("shadows");
            var range=typeof(InspectorTestRig).GetField("authoredRange");
            Assert.That(InspectorFieldPacking.Classify(number,InspectorWidget.Default),Is.EqualTo(ShortFieldKind.Number));
            Assert.That(InspectorFieldPacking.Classify(toggle,InspectorWidget.Switch),Is.EqualTo(ShortFieldKind.Toggle));
            Assert.That(InspectorFieldPacking.Classify(number,InspectorWidget.Meter),Is.EqualTo(ShortFieldKind.FullRow));
            Assert.That(InspectorFieldPacking.Classify(range,InspectorWidget.Default),Is.EqualTo(ShortFieldKind.FullRow));
            Assert.That(InspectorFieldPacking.Fits(430,79,ShortFieldKind.Number),Is.True);
            Assert.That(InspectorFieldPacking.Fits(295,79,ShortFieldKind.Toggle),Is.False);
            Assert.That(InspectorFieldPacking.Fits(430,201,ShortFieldKind.Toggle),Is.False);
            var group = new ConfigFormGroup();
            Assert.That(group.Copy().pairShortFields,Is.False);
            group.pairShortFields = true;
            Assert.That(group.Copy().pairShortFields,Is.True);
        }

        [Test]
        public void FilteredActionGridOccupiesExactlyItsVisibleRows()
        {
            var empty=new InspectorChoiceGrid.Layout(0,430,108,4,16);
            var only=new InspectorChoiceGrid.Layout(1,430,108,4,16);
            var full=new InspectorChoiceGrid.Layout(12,430,108,4,16);
            var over=new InspectorChoiceGrid.Layout(13,430,108,4,16);
            Assert.That(empty.Height,Is.Zero);
            Assert.That(only.Columns,Is.EqualTo(1));
            Assert.That(only.Height,Is.EqualTo(27));
            Assert.That(only.Scrolls,Is.False);
            Assert.That(full.Rows,Is.EqualTo(4));
            Assert.That(full.Height,Is.EqualTo(120));
            Assert.That(full.Scrolls,Is.False);
            Assert.That(over.Rows,Is.EqualTo(5));
            Assert.That(over.Height,Is.EqualTo(120));
            Assert.That(over.FullHeight,Is.EqualTo(151));
            Assert.That(over.Scrolls,Is.True);
            var barChangesColumns=new InspectorChoiceGrid.Layout(12,454,110,2,16);
            Assert.That(barChangesColumns.Columns,Is.EqualTo(3));
            Assert.That(barChangesColumns.Rows,Is.EqualTo(4));
        }

        [Test]
        public void FieldDropUsesTheSameInsertionGapsForPreviewAndCommit()
        {
            var first = new ConfigFormSlot { path = "First" };
            var middle = new ConfigFormSlot { path = "Middle" };
            var last = new ConfigFormSlot { path = "Last" };
            var group = new ConfigFormGroup { fields = { first, middle, last } };
            var other = new ConfigFormGroup();

            Assert.That(ConfigFormWindow.TryGetDropIndex(group, first, group, 0, out _), Is.False);
            Assert.That(ConfigFormWindow.TryGetDropIndex(group, first, group, 1, out _), Is.False);
            Assert.That(ConfigFormWindow.TryGetDropIndex(group, first, group, 3, out int append), Is.True);
            Assert.That(append, Is.EqualTo(2));
            Assert.That(ConfigFormWindow.TryGetDropIndex(group, last, group, 0, out int prepend), Is.True);
            Assert.That(prepend, Is.Zero);
            Assert.That(ConfigFormWindow.TryGetDropIndex(group, first, other, 5, out int empty), Is.True);
            Assert.That(empty, Is.Zero);
            Assert.That(ConfigFormWindow.TryGetDropIndex(group, new ConfigFormSlot(), other, 0, out _), Is.False);
            Assert.That(ConfigFormWindow.TryGetDropIndex(null, null, null, 0, out _), Is.False);
            Assert.That(ConfigFormWindow.TryGetDropIndex(group, first, null, 0, out _), Is.True);
            Assert.That(ConfigFormWindow.TryGetDropIndex(null, null, other, 0, out _), Is.True);
        }

        [Test]
        public void StereoPreviewKeepsPeaksFromBothChannels()
        {
            var bins = InspectorCharts.BinPeaks(new[] { .2f, -.6f, .9f, -.1f, .4f, -.3f, .1f, -.8f }, 2);
            Assert.That(bins, Is.EqualTo(new[] { .9f, -.6f, .4f, -.8f }));
        }

        [Test]
        public void LongPreviewRetainsAnIsolatedTransientAndEmptyClipsHaveNoWave()
        {
            var imported = new float[2048];
            imported[2046] = 1f;
            imported[2047] = -.8f;
            var bins = InspectorCharts.BinPeaks(imported, 1);
            Assert.That(bins.Length, Is.LessThan(imported.Length));
            Assert.That(bins[bins.Length-2], Is.EqualTo(1f));
            Assert.That(bins[bins.Length-1], Is.EqualTo(-.8f));
            Assert.That(InspectorCharts.BinPeaks(null, 1), Is.Null);
            Assert.That(InspectorCharts.BinPeaks(new float[1], 2), Is.Null);
            Assert.That(InspectorCharts.BinPeaks(imported, 0), Is.Null);
        }

        [Test]
        public void WidgetRowsReserveExactInputsAndReflowTheWholeScale()
        {
            InspectorWidgetRow Plan(InspectorWidget kind, float width, float caption = 74, float choices = 180) =>
                new(kind, width, caption, choices, 13, 12, 16);
            var meter = Plan(InspectorWidget.Meter, 405);
            var box = new Rect(0, 0, 405, meter.Height);
            Assert.That(meter.Flow, Is.EqualTo(InspectorWidgetFlow.Inline));
            Assert.That(meter.Height, Is.EqualTo(26));
            Assert.That(meter.Caption(box).xMax, Is.LessThan(meter.Scale(box).xMin));
            Assert.That(meter.Scale(box).xMax, Is.LessThan(meter.Number(box).xMin));
            Assert.That(meter.Number(box).xMax, Is.EqualTo(meter.Unit(box).xMin));
            Assert.That(meter.Number(box).width, Is.GreaterThanOrEqualTo(60));
            Assert.That(Plan(InspectorWidget.Meter, 260, 112).Flow, Is.EqualTo(InspectorWidgetFlow.Stacked));
            var interval = Plan(InspectorWidget.Interval, 154);
            box = new Rect(0, 0, 154, interval.Height);
            Assert.That(interval.Flow, Is.EqualTo(InspectorWidgetFlow.SeparateScale));
            Assert.That(interval.Caption(box).yMax, Is.LessThan(interval.Scale(box).yMin));
            Assert.That(interval.Scale(box).yMax, Is.LessThan(interval.Number(box).yMin));
            Assert.That(interval.Number(box).xMin, Is.GreaterThanOrEqualTo(box.xMin));
            Assert.That(Plan(InspectorWidget.Segments, 420).Flow, Is.EqualTo(InspectorWidgetFlow.Inline));
            Assert.That(Plan(InspectorWidget.Segments, 250, 92).Flow, Is.EqualTo(InspectorWidgetFlow.Stacked));
            Assert.That(Plan(InspectorWidget.Segments, 200, 95, 312).Flow, Is.EqualTo(InspectorWidgetFlow.Menu));
        }

        [Test]
        public void HeaderAndCompactMetersKeepClickTargetsSeparate()
        {
            foreach (float width in new[] { 265, 295, 365, 426, 552 })
            {
                bool stacked = InspectorHeaderLayout.ShouldStack(width, true, 2);
                var box = new Rect(12, 28, width, InspectorHeaderLayout.Height(stacked, 2));
                var header = new InspectorHeaderLayout(box, true, 2, stacked);
                Assert.That(header.Identity.Overlaps(header.Artwork), Is.False);
                Assert.That(header.First.Overlaps(header.Editor), Is.False);
                Assert.That(header.Second.Overlaps(header.First), Is.False);
                Assert.That(header.Second.xMax, Is.LessThanOrEqualTo(box.xMax));
                Assert.That(header.Second.yMax, Is.LessThanOrEqualTo(box.yMax));
                Assert.That(header.Editor.width, Is.GreaterThanOrEqualTo(82));
            }
            var narrow = new InspectorWidgetRow(InspectorWidget.Meter, 264, 62, 0, 9, 11, 11);
            Assert.That(narrow.Flow, Is.EqualTo(InspectorWidgetFlow.Stacked));
            var bounds = new Rect(10, 45, 264, narrow.Height);
            Assert.That(narrow.Caption(bounds).xMax, Is.LessThan(narrow.Number(bounds).xMin));
            Assert.That(narrow.Number(bounds).yMax, Is.LessThan(narrow.Scale(bounds).yMin));
            Assert.That(narrow.Scale(bounds).width, Is.GreaterThan(240));
        }
    }
}
