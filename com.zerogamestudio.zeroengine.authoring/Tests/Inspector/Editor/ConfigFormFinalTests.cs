using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Preview;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class ConfigFormFinalTests
    {
        private string folder, folderGuid, samplePath, templatePath, templateGuid;
        private bool gate;
        private ConfigFormsTestConfiguration asset;
        private ConfigFormLayout layout;
        private ConfigFormValueDraft draft;

        [SetUp]
        public void SetUp()
        {
            gate = ConfigFormPreview.IsActive;
            ConfigFormPreview.Activate();
            string token = "InspectorTest_" + Guid.NewGuid().ToString("N");
            folderGuid = AssetDatabase.CreateFolder("Assets", token);
            folder = AssetDatabase.GUIDToAssetPath(folderGuid);
            Assert.That(folder, Is.EqualTo("Assets/" + token));
            samplePath = folder + "/Sample.asset";
            asset = ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            AssetDatabase.CreateAsset(asset, samplePath);
            layout = ScriptableObject.CreateInstance<ConfigFormLayout>();
            layout.targetScript = MonoScript.FromScriptableObject(asset);
            Assert.That(AssetDatabase.TryGetGUIDAndLocalFileIdentifier(layout.targetScript, out string scriptGuid, out long localId));
            templatePath = $"{InspectorLayoutStore.AssetRoot}/Form_{scriptGuid}_{localId}.asset";
            Assert.That(File.Exists(templatePath) || File.Exists(templatePath + ".meta"), Is.False, "A preexisting template is outside this test.");
            layout.groups.Add(new ConfigFormGroup { label = "Original" });
            draft = ConfigFormValueDraft.Open(asset);
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                draft?.Dispose();
                if (layout) UnityEngine.Object.DestroyImmediate(layout);
                if (!string.IsNullOrEmpty(templateGuid) && AssetDatabase.AssetPathToGUID(templatePath, AssetPathToGUIDOptions.OnlyExistingAssets) == templateGuid)
                    Assert.That(AssetDatabase.DeleteAsset(templatePath), Is.True);
                if (!string.IsNullOrEmpty(folderGuid) && AssetDatabase.GUIDToAssetPath(folderGuid) == folder)
                    Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
            }
            finally
            {
                if (!gate) ConfigFormPreview.Gate.SetEnabled(false);
                templateGuid = folderGuid = null;
            }
        }

        private void Edit(string path, float value)
        {
            using var p = draft.Data.FindProperty(path);
            p.floatValue = value;
            draft.Data.ApplyModifiedPropertiesWithoutUndo();
        }

        private ConfigFormLayout Existing()
        {
            var saved = InspectorLayoutStore.SaveTemplate(layout, null, null);
            templateGuid = InspectorLayoutStore.TemplateIdentity(saved);
            return saved;
        }

        [Test]
        public void AuthoringAWidgetPersistsOnlyTheLayoutAndKeepsItsScale()
        {
            using var source = new SerializedObject(asset);
            using var field = source.FindProperty("cooldown");
            var member = ConfigFormSuggestedLayout.FindField(asset.GetType(),field.propertyPath);
            Assert.That(InspectorWidgetCatalog.Options(field, member), Does.Contain(InspectorWidget.Meter));
            var slot=new ConfigFormSlot {path="cooldown",signature=$"{field.propertyType}:{field.type}",label="Delay",
                display=new InspectorDisplay {widget=InspectorWidget.Meter,minimum=0,maximum=2,tone=InspectorTone.Amber,unit="s"}};
            layout.groups[0].fields.Add(slot);
            var before=File.ReadAllBytes(samplePath);
            var saved=Existing();
            AssetDatabase.ImportAsset(templatePath,ImportAssetOptions.ForceSynchronousImport);
            var copy=InspectorLayoutStore.Load(asset).groups[0].fields[0].Copy();
            Assert.That(copy.display.widget,Is.EqualTo(InspectorWidget.Meter));
            Assert.That(copy.display.tone,Is.EqualTo(InspectorTone.Amber));
            Assert.That(copy.display.maximum,Is.EqualTo(2));
            Assert.That(copy.display.unit,Is.EqualTo("s"));
            Assert.That(asset.cooldown,Is.EqualTo(4));
            Assert.That(File.ReadAllBytes(samplePath),Is.EqualTo(before));
            Assert.That(saved,Is.Not.Null);
        }

        [Test]
        public void CoverAndSectionChangesRoundTripIndependentlyOfAssetValues()
        {
            var bytes = File.ReadAllBytes(samplePath);
            var saved = Existing();
            Assert.That(saved.groups[0].role, Is.EqualTo(InspectorSectionRole.General));
            string baseline = EditorJsonUtility.ToJson(saved);
            layout.assetKind = "Lighting";
            layout.coverTone = InspectorTone.Amber;
            InspectorLayoutStore.SaveTemplate(layout,templateGuid,baseline);
            Assert.That(saved.assetKind, Is.EqualTo("Lighting"));
            Assert.That(saved.coverTone, Is.EqualTo(InspectorTone.Amber));
            baseline = EditorJsonUtility.ToJson(saved);
            layout.groups[0].role = InspectorSectionRole.Media;
            InspectorLayoutStore.SaveTemplate(layout,templateGuid,baseline);
            AssetDatabase.ImportAsset(templatePath,ImportAssetOptions.ForceSynchronousImport);
            Assert.That(InspectorLayoutStore.Load(asset).groups[0].Copy().role,Is.EqualTo(InspectorSectionRole.Media));
            Assert.That(File.ReadAllBytes(samplePath),Is.EqualTo(bytes));
        }

        [Test]
        public void CompactSwitchRespectsTheHostTransactionAndUndo()
        {
            using var toggle = draft.Data.FindProperty("shadows");
            var member = ConfigFormSuggestedLayout.FindField(asset.GetType(),"shadows");
            var display = InspectorWidgetCatalog.Default(InspectorWidget.Switch,toggle);
            var binding = InspectorFieldBinding.Create(toggle,member,display);
            Assert.That(binding,Is.Not.Null);
            Assert.That(binding.Commit(toggle,true,true),Is.False);
            Assert.That(binding.Commit(toggle,true,false),Is.True);
            draft.Data.ApplyModifiedProperties();
            Assert.That(asset.shadows,Is.True);
            Assert.That(draft.Save(layout,draft.ReviewForConfirmation(layout)),Is.EqualTo(1));
            Assert.That(asset.shadows,Is.False);
            Undo.PerformUndo();
            Assert.That(asset.shadows,Is.True);
        }

        [Test]
        public void IntervalAndSegmentsWriteThroughTheReviewedDraft()
        {
            using(var range=draft.Data.FindProperty("interval"))
            {
                var member = ConfigFormSuggestedLayout.FindField(asset.GetType(), "interval");
                var binding = InspectorFieldBinding.Create(range, member, InspectorWidgetCatalog.Default(InspectorWidget.Interval, range));
                Assert.That(binding, Is.Not.Null);
                Assert.That(binding.Commit(range, range.vector2Value, new Vector2(3, 7)), Is.True);
            }
            using(var toggle=draft.Data.FindProperty("shadows"))
            {
                var member = ConfigFormSuggestedLayout.FindField(asset.GetType(), "shadows");
                var binding = InspectorFieldBinding.Create(toggle, member, InspectorWidgetCatalog.Default(InspectorWidget.Segments, toggle));
                Assert.That(binding, Is.Not.Null);
                Assert.That(binding.Commit(toggle, toggle.boolValue, false), Is.True);
            }
            draft.Data.ApplyModifiedProperties();
            Assert.That(asset.shadows,Is.True);
            Assert.That(draft.Save(layout,draft.ReviewForConfirmation(layout)),Is.EqualTo(2));
            Assert.That(asset.interval,Is.EqualTo(new Vector2(3,7)));
            Assert.That(asset.shadows,Is.False);
            Undo.PerformUndo();
            Assert.That(asset.interval,Is.EqualTo(new Vector2(2,8)));
            Assert.That(asset.shadows,Is.True);
        }

        [Test]
        public void InvalidScalesAndNonfiniteValuesFallBackSafely()
        {
            var spec=new InspectorDisplay {widget=InspectorWidget.Interval,minimum=3,maximum=3};
            Assert.That(spec.Valid,Is.False);
            spec.minimum=float.NaN;Assert.That(spec.Valid,Is.False);
            Assert.That(InspectorFieldBinding.Drawable(new Vector2(0,float.PositiveInfinity)),Is.False);
            Assert.That(InspectorFieldBinding.Drawable(-5f),Is.True);
        }

        [Test]
        public void NestedEqualLengthChangesArePagedAndIndividuallyRevertible()
        {
            using (var list = draft.Data.FindProperty("steps")) list.MoveArrayElement(0, 1);
            draft.Data.ApplyModifiedPropertiesWithoutUndo();
            Edit("cooldown", 3.25f);
            var reviewed = draft.ReviewForConfirmation(layout);
            Assert.That(reviewed.Count, Is.EqualTo(2));
            using var left = draft.Baseline.FindProperty("steps");
            using var right = draft.Data.FindProperty("steps");
            var first = ConfigFormPropertyDiff.Page(left, right, 0, 2, out bool more);
            var second = ConfigFormPropertyDiff.Page(left, right, 2, 2, out bool stillMore);
            Assert.That(more && !stillMore);
            Assert.That(first[0].Label, Does.Contain("第 1 项"));
            Assert.That(first[0].Before, Is.EqualTo("Alpha"));
            Assert.That(first[0].After, Is.EqualTo("Beta"));
            Assert.That(second[0].Label, Does.Contain("第 2 项"));
            draft.RevertDraft(reviewed.Single(change => change.Path == "steps"));
            var remaining = draft.ReviewForConfirmation(layout);
            Assert.That(remaining.Single().Path, Is.EqualTo("cooldown"));
            Assert.That(draft.Save(layout, remaining), Is.EqualTo(1));
            Assert.That(asset.steps[0].name, Is.EqualTo("Alpha"));
            Assert.That(asset.cooldown, Is.EqualTo(3.25f));
        }

        [Test]
        public void DraftOpenedAfterExternalWriteUsesTheActualFileAsItsBaseline()
        {
            draft.Dispose();
            string disk = File.ReadAllText(samplePath).Replace("cooldown: 4", "cooldown: 12").Replace("keep: 9", "keep: 31");
            File.WriteAllText(samplePath, disk);
            draft = ConfigFormValueDraft.Open(asset);
            Edit("cooldown", 3.25f);
            var reviewed = draft.ReviewForConfirmation(layout);
            Assert.That(reviewed.Single().Before, Is.EqualTo("12"));
            draft.Save(layout, reviewed);
            Assert.That(File.ReadAllText(samplePath), Does.Contain("keep: 31"));
        }

        [Test]
        public void RevertRejectsAReEditedFieldWithoutLosingTheLatestValue()
        {
            Edit("cooldown", 3.25f);
            var stale = draft.ReviewForConfirmation(layout).Single();
            Edit("cooldown", 2.5f);
            Assert.Throws<InvalidOperationException>(() => draft.RevertDraft(stale));
            Assert.That(draft.ReviewForConfirmation(layout).Single().After, Is.EqualTo("2.5"));
            Assert.That(asset.cooldown, Is.EqualTo(4));
        }

        [Test]
        public void ExternalFileConflictCanAdoptOneFieldAndRetainAnother()
        {
            Edit("cooldown", 3.25f);
            Edit("steps.Array.data[1].weight", 7);
            var earlier = draft.ReviewForConfirmation(layout);
            File.WriteAllText(samplePath, File.ReadAllText(samplePath).Replace("cooldown: 4", "cooldown: 12"));
            Assert.Throws<InvalidOperationException>(() => draft.Save(layout, earlier));
            var conflict = draft.ReviewForConfirmation(layout).Single(change => change.Conflict);
            Assert.That(conflict.Path, Is.EqualTo("cooldown"));
            draft.AcceptSource(conflict);
            Assert.That(draft.Save(layout, draft.ReviewForConfirmation(layout)), Is.EqualTo(1));
            Assert.That(asset.cooldown, Is.EqualTo(12));
            Assert.That(asset.steps[1].weight, Is.EqualTo(7));
        }

        [Test]
        public void CombinedExistingTemplateAndValuesUndoTogether()
        {
            var saved = Existing();
            string json = EditorJsonUtility.ToJson(saved), stamp = ConfigFormAssetWrite.FileStamp(saved);
            layout.groups[0].label = "Reviewed layout";
            Edit("cooldown", 3.25f);
            var plan = InspectorLayoutStore.PrepareTemplate(layout, templateGuid, json, stamp);
            var reviewed = draft.ReviewForConfirmation(layout);
            Assert.That(draft.SaveWithTemplate(layout, reviewed, plan), Is.EqualTo(1));
            Assert.That(File.ReadAllText(samplePath), Does.Contain("cooldown: 3.25"));
            Assert.That(File.ReadAllText(templatePath), Does.Contain("Reviewed layout"));
            Undo.PerformUndo();
            Assert.That(saved.groups[0].label, Is.EqualTo("Original"));
            Assert.That(asset.cooldown, Is.EqualTo(4));
            Assert.That(asset.keep, Is.EqualTo(9));
        }

        [Test]
        public void TemplateFileCollisionBeforeSavePreservesBothDrafts()
        {
            var saved = Existing();
            string stamp = ConfigFormAssetWrite.FileStamp(saved), json = EditorJsonUtility.ToJson(saved);
            layout.groups[0].label = "My layout";
            Edit("cooldown", 3.25f);
            var plan = InspectorLayoutStore.PrepareTemplate(layout, templateGuid, json, stamp);
            var reviewed = draft.ReviewForConfirmation(layout);
            var originalBytes = File.ReadAllBytes(samplePath);
            string external = File.ReadAllText(templatePath).Replace("label: Original", "label: External");
            File.WriteAllText(templatePath, external);
            Assert.Throws<InvalidOperationException>(() => InspectorLayoutStore.PrepareTemplate(layout, templateGuid, json, stamp));
            Assert.Throws<InvalidOperationException>(() => draft.SaveWithTemplate(layout, reviewed, plan));
            Assert.That(File.ReadAllText(templatePath), Is.EqualTo(external));
            Assert.That(File.ReadAllBytes(samplePath), Is.EqualTo(originalBytes));
            Assert.That(draft.CountChanges(), Is.EqualTo(1));
            Assert.That(layout.groups[0].label, Is.EqualTo("My layout"));
        }

        [Test]
        public void NewTemplateAndValuesSaveInSameOperation()
        {
            Edit("cooldown", 2.5f);
            var plan = InspectorLayoutStore.PrepareTemplate(layout, null, null, null);
            Assert.That(draft.SaveWithTemplate(layout, draft.ReviewForConfirmation(layout), plan), Is.EqualTo(1));
            templateGuid = InspectorLayoutStore.TemplateIdentity(plan.Result);
            Assert.That(templateGuid, Is.Not.Null.And.Not.Empty);
            Assert.That(File.ReadAllText(templatePath), Does.Contain("label: Original"));
            Assert.That(File.ReadAllText(samplePath), Does.Contain("cooldown: 2.5"));
            Undo.PerformUndo();
            Assert.That(asset.cooldown, Is.EqualTo(4));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(templatePath), Is.Null, "Undo left the created layout active.");
            Undo.PerformRedo();
            Assert.That(asset.cooldown, Is.EqualTo(2.5f));
            Assert.That(InspectorLayoutStore.TemplateIdentity(InspectorLayoutStore.Load(asset)), Is.EqualTo(templateGuid));
        }

        [Test]
        public void NewTemplateCollisionAfterReviewPreservesBothFiles()
        {
            Edit("cooldown", 3.25f);
            var plan = InspectorLayoutStore.PrepareTemplate(layout, null, null, null);
            var reviewed = draft.ReviewForConfirmation(layout);
            var originalBytes = File.ReadAllBytes(samplePath);
            var occupant = Existing();
            var otherBytes = File.ReadAllBytes(templatePath);
            Assert.Throws<InvalidOperationException>(() => plan.CheckDiskBaseline());
            Assert.Throws<InvalidOperationException>(() => draft.SaveWithTemplate(layout, reviewed, plan));
            Assert.That(File.ReadAllBytes(templatePath), Is.EqualTo(otherBytes));
            Assert.That(InspectorLayoutStore.TemplateIdentity(occupant), Is.EqualTo(templateGuid));
            Assert.That(File.ReadAllBytes(samplePath), Is.EqualTo(originalBytes));
            Assert.That(asset.cooldown, Is.EqualTo(4));
            Assert.That(draft.CountChanges(), Is.EqualTo(1));
        }

        [Test]
        public void RecoveryRefusalKeepsTheLastWriterAndExplainsBothFailures()
        {
            byte[] original = File.ReadAllBytes(samplePath);
            byte[] later = null;
            var failure = Assert.Throws<InvalidOperationException>(() =>
                ConfigFormAssetWrite.CommitWithFinalizer("Conflicting file", new ScriptableObject[] { asset },
                    () => { asset.cooldown = 3.25f; return true; }, null, () =>
                    {
                        File.AppendAllText(samplePath, "\n");
                        later = File.ReadAllBytes(samplePath);
                        throw new InvalidOperationException("layout collision");
                    }, null));
            Assert.That(failure.InnerException?.Message, Is.EqualTo("layout collision"));
            StringAssert.Contains("InvalidOperationException 0x", failure.Message);
            StringAssert.Contains("重新导入", failure.Message);
            StringAssert.Contains("layout collision", failure.Message);
            CollectionAssert.AreEqual(later, File.ReadAllBytes(samplePath));
            string backup = Directory.GetFiles(folder, ".Sample.asset.*.tmp").Single();
            CollectionAssert.AreEqual(original, File.ReadAllBytes(backup));
            StringAssert.Contains(Path.GetFileName(backup), failure.Message);
            StringAssert.Contains("重启 Unity", failure.Message);
            bool invoked = false;
            var blocked = Assert.Throws<InvalidOperationException>(() =>
                ConfigFormAssetWrite.Commit("Stale view", new ScriptableObject[] { asset }, () => invoked = true));
            Assert.IsFalse(invoked);
            StringAssert.Contains(Path.GetFileName(backup), blocked.Message);
            CollectionAssert.AreEqual(later, File.ReadAllBytes(samplePath));
            File.Delete(backup);
        }

        [Test]
        public void NewTemplateLateCollisionRollsBackAlreadyWrittenFile()
        {
            var plan = InspectorLayoutStore.PrepareTemplate(layout, null, null, null);
            byte[] original = File.ReadAllBytes(samplePath);
            string otherPath = folder + "/" + Path.GetFileName(templatePath);
            byte[] written = null, other = null;
            var error = Assert.Throws<InvalidOperationException>(() =>
                ConfigFormAssetWrite.CommitWithFinalizer("Test concurrent layout creation", new ScriptableObject[]{asset},
                    () => { asset.cooldown = 3.25f; return true; }, null, () =>
                    {
                        written = File.ReadAllBytes(samplePath);
                        var concurrent = ScriptableObject.CreateInstance<ConfigFormLayout>();
                        concurrent.CopyFrom(layout);
                        AssetDatabase.CreateAsset(concurrent, otherPath);
                        other = File.ReadAllBytes(otherPath);
                        plan.CreateIfNeeded(InspectorLayoutStore.CreateTemplateUndo);
                    }, plan.UndoCreation));
            Assert.That(written, Is.Not.Null.And.Not.EqualTo(original), "The value write must precede the collision.");
            Assert.That(other, Is.Not.Null);
            Assert.That(File.ReadAllBytes(otherPath), Is.EqualTo(other), error.ToString());
            Assert.That(File.ReadAllBytes(samplePath), Is.EqualTo(original), error.ToString());
            Assert.IsNull(ConfigFormWriteGuard.Find(asset));
            Assert.That(asset.cooldown, Is.EqualTo(4));
            Assert.That(EditorUtility.IsDirty(asset), Is.False);
        }

        [Test]
        public void SameNameSamplesAndSubassetsKeepDistinctStableLabels()
        {
            AssetDatabase.CreateFolder(folder, "A");
            AssetDatabase.CreateFolder(folder, "B");
            var first = ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            var second = ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            var child = ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            AssetDatabase.CreateAsset(first, folder + "/A/Profile.asset");
            AssetDatabase.CreateAsset(second, folder + "/B/Profile.asset");
            child.name = first.name;
            AssetDatabase.AddObjectToAsset(child, first);
            var labels = new InspectorSampleLabels(new ScriptableObject[]{first, second, child});
            var reverse = new InspectorSampleLabels(new ScriptableObject[]{child, second, first});
            var names = new System.Collections.Generic.HashSet<string>();
            foreach (var item in new[]{first, second, child})
            {
                Assert.That(names.Add(labels.Name(item)), Is.True);
                Assert.That(labels.Name(item), Is.EqualTo(reverse.Name(item)));
            }
            Assert.That(labels.Name(first), Does.Contain("A"));
            Assert.That(labels.Name(second), Does.Contain("B"));
        }

        [Test]
        public void InspectorGate_DefaultsToReleasedAndSupportsOptOut()
        {
            Assert.That(ConfigFormPreview.Declaration.Stage, Is.EqualTo(FeatureReleaseStage.Released));
            Assert.That(ConfigFormPreview.Declaration.ProductionEnabled, Is.True);
            Assert.That(ConfigFormPreview.IsActive, Is.True);
            InspectorWorkbench.SetEnabled(false);
            Assert.That(ConfigFormPreview.IsActive, Is.False);
            InspectorWorkbench.SetEnabled(true);
            Assert.That(ConfigFormPreview.IsActive, Is.True);
        }
    }
}
