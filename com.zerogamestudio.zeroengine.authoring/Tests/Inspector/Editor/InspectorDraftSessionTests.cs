using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class InspectorDraftSessionTests
    {
        private ConfigFormsTestConfiguration asset;
        private InspectorDraftSession draft;
        private string folder, folderGuid, path;
        private bool wasEnabled;

        [SetUp]
        public void Setup()
        {
            wasEnabled = InspectorWorkbench.Enabled;
            if (!wasEnabled) InspectorWorkbench.SetEnabled(true);
            folder = "Assets/InspectorDraftSession_" + Guid.NewGuid().ToString("N");
            folderGuid = AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            path = folder + "/Example.asset";
            asset = ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            AssetDatabase.CreateAsset(asset, path);
            draft = InspectorDraftSession.Open(asset);
        }

        [TearDown]
        public void TearDown()
        {
            if (draft) draft.Dispose();
            if (!string.IsNullOrEmpty(folderGuid) && AssetDatabase.GUIDToAssetPath(folderGuid) == folder)
                AssetDatabase.DeleteAsset(folder);
            if (!wasEnabled) InspectorWorkbench.SetEnabled(false);
        }

        private void Edit(float value)
        {
            draft.Data.FindProperty("cooldown").floatValue = value;
            draft.Data.ApplyModifiedPropertiesWithoutUndo();
        }

        [Test]
        public void IsolatedReviewRevertAndSaveWithUndo()
        {
            Assert.That(draft.HasChanges, Is.False);
            Edit(6);
            Assert.That(draft.HasChanges, Is.True);
            Assert.That(asset.cooldown, Is.EqualTo(4));
            var changes = draft.Review();
            Assert.That(changes.Changes.Single().Path, Is.EqualTo("cooldown"));
            draft.Revert(changes, "cooldown");
            Assert.That(draft.HasChanges, Is.False);
            Assert.That(draft.Review().Changes, Is.Empty);
            Edit(7);
            var proposed = draft.Review();
            Assert.That(draft.Apply(proposed), Is.EqualTo(1));
            Assert.That(asset.cooldown, Is.EqualTo(7));
            Assert.That(draft.HasChanges, Is.False);
            Assert.That(draft.Review().Changes, Is.Empty);
            Undo.PerformUndo();
            Assert.That(asset.cooldown, Is.EqualTo(4));
        }

        [Test]
        public void WorksWhenSharedInspectorPanelIsDisabled()
        {
            draft.Dispose();
            draft = null;
            InspectorWorkbench.SetEnabled(false);
            draft = InspectorDraftSession.Open(asset);
            Edit(9);
            var proposed = draft.Review();
            Assert.That(draft.Apply(proposed), Is.EqualTo(1));
            Assert.That(asset.cooldown, Is.EqualTo(9));
        }

        [Test]
        public void StaleReviewOrInvalidDraftDoesNotChangeSource()
        {
            Edit(5);
            var old = draft.Review();
            draft.Data.FindProperty("cooldown").floatValue = 5.5f;
            Assert.Throws<InvalidOperationException>(() => draft.Review());
            draft.Data.ApplyModifiedPropertiesWithoutUndo();
            Edit(6);
            Assert.Throws<InvalidOperationException>(() => draft.Apply(old));
            var current = draft.Review();
            Assert.Throws<ArgumentException>(() => draft.Apply(current, _ => throw new ArgumentException("blocked")));
            Assert.Throws<InvalidOperationException>(() => draft.Apply(current, _ => Edit(7)));
            Assert.That(asset.cooldown, Is.EqualTo(4));
        }

        [Test]
        public void SourceChangeOnDiskRejectsEvenACleanEditorObject()
        {
            Edit(6);
            var current = draft.Review();
            File.AppendAllText(path, "\n");
            var written = File.ReadAllBytes(path);
            Assert.Throws<InvalidOperationException>(() => draft.Apply(current));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(written));
        }

        [Test]
        public void ArraysRevertAsOneFieldAndSessionsDoNotCompete()
        {
            Assert.Throws<InvalidOperationException>(() => InspectorDraftSession.Open(asset));
            using var workbench = new InspectorWorkbenchSession();
            Assert.Throws<InvalidOperationException>(() => workbench.Open(asset));
            draft.Data.FindProperty("steps").MoveArrayElement(0,1);
            draft.Data.ApplyModifiedPropertiesWithoutUndo();
            var diff = draft.Review();
            Assert.That(diff.Changes.Single().IsStructured, Is.True);
            draft.Revert(diff, "steps");
            Assert.That(draft.Review().Changes.Count, Is.Zero);
            draft.Dispose();
            Assert.That(InspectorDraftSession.IsOpen(asset),Is.False);
            Assert.DoesNotThrow(() => workbench.Open(asset));
        }

        [Test]
        public void WriteVerificationFailureRestoresOldBytes()
        {
            byte[] prior = File.ReadAllBytes(path);
            Edit(6);
            var accepted = draft.Review();
            asset.limitDuringSave = true;
            try
            {
                Assert.Throws<InvalidOperationException>(() => draft.Apply(accepted));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(prior));
                Assert.That(asset.cooldown, Is.EqualTo(4));
            }
            finally { asset.limitDuringSave = false; }
        }

        [Test]
        public void ExternalSerializedObjectAndUndoSyncOnFirstRead()
        {
            using (var external = new SerializedObject(draft.WorkingCopy))
            {
                Undo.IncrementCurrentGroup();
                external.FindProperty("cooldown").floatValue = 9f;
                external.ApplyModifiedProperties();
            }
            Assert.That(draft.HasChanges, Is.True);
            var reviewed = draft.Review();
            Assert.That(reviewed.Changes.Select(c => c.Path), Is.EqualTo(new[] { "cooldown" }));
            Undo.PerformUndo();
            Assert.That(draft.HasChanges, Is.False);
            Assert.That(draft.Review().Changes.Count, Is.Zero);
        }

        [Test]
        public void ReloadRefreshesAfterExternalDiskChangeWhileKeepingExclusiveLock()
        {
            Edit(7f);
            string yaml = File.ReadAllText(path);
            File.WriteAllText(path, yaml.Replace("cooldown: 4", "cooldown: 11"));
            Assert.Throws<InvalidOperationException>(() => draft.Review());
            Assert.Throws<InvalidOperationException>(() => InspectorDraftSession.Open(asset));
            draft.Reload();
            Assert.That(draft.HasChanges, Is.False);
            Assert.That(((ConfigFormsTestConfiguration)draft.WorkingCopy).cooldown, Is.EqualTo(11f));
            Assert.Throws<InvalidOperationException>(() => InspectorDraftSession.Open(asset));
            var valuesField = typeof(InspectorDraftSession).GetField("values", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            ((IDisposable)valuesField.GetValue(draft)).Dispose();
            valuesField.SetValue(draft, null);
            Assert.That(InspectorDraftSession.IsOpen(asset), Is.False);
            using var other = InspectorDraftSession.Open(asset);
            Assert.Throws<ObjectDisposedException>(() => draft.Reload());
        }
    }
}
