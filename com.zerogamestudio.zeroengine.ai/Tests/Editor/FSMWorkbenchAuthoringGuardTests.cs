using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.AI.Editor;

namespace ZeroEngine.AI.Tests
{
    [TestFixture]
    public sealed class FSMWorkbenchAuthoringGuardTests
    {
        private sealed class DummyAsset : ScriptableObject
        {
            public string Value = "initial";
        }

        [Test]
        public void ApplyAuthoringMutation_NoOpEdit_DoesNotMarkAssetDirty()
        {
            var asset = ScriptableObject.CreateInstance<DummyAsset>();
            try
            {
                EditorUtility.ClearDirty(asset);
                var model = new FSMWorkbenchModel();
                model.Nodes.Add(new WorkbenchNodeModel { Id = "Idle", DisplayName = "Idle", IsInitial = true });
                model.MarkCommitted();
                Assert.IsFalse(model.HasUnsavedChanges);

                bool changed = FSMWorkbenchWindow.ApplyAuthoringMutation(
                    model,
                    asset,
                    "No-Op Edit",
                    () => model.Nodes[0].DisplayName = "Idle");

                Assert.IsFalse(changed, "Identical fingerprint must not report mutation.");
                Assert.IsFalse(EditorUtility.IsDirty(asset), "No-op authoring callback must never fake-dirty the asset.");
                Assert.IsFalse(model.HasUnsavedChanges);

                bool mutated = FSMWorkbenchWindow.ApplyAuthoringMutation(
                    model,
                    asset,
                    "Rename Idle",
                    () => model.Nodes[0].DisplayName = "Idle_Patrol");

                Assert.IsTrue(mutated);
                Assert.IsTrue(EditorUtility.IsDirty(asset), "Real structural change must mark target asset dirty.");
                Assert.IsTrue(model.HasUnsavedChanges);
                Assert.IsTrue(model.TryCommitIfChanged(out _));
                Assert.IsFalse(model.HasUnsavedChanges);
            }
            finally
            {
                Object.DestroyImmediate(asset);
            }
        }
    }
}
