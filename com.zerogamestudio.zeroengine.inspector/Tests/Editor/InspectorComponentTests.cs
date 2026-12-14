using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector.Tests
{
    public sealed class InspectorComponentTests
    {
        private Scene scene;
        private string folder, folderGuid, prefabPath, layoutGuid;
        private InspectorTestRig asset, instance;
        private bool oldGate;

        [SetUp]
        public void SetUp()
        {
            oldGate = ConfigFormPreview.IsActive;
            ConfigFormPreview.Activate();
            string name = "InspectorRigTest_" + Guid.NewGuid().ToString("N");
            folderGuid = AssetDatabase.CreateFolder("Assets", name);
            folder = AssetDatabase.GUIDToAssetPath(folderGuid);
            Assert.That(folder, Is.EqualTo("Assets/" + name));
            scene = EditorSceneManager.NewPreviewScene();
            var author = EditorUtility.CreateGameObjectWithHideFlags("Rig", HideFlags.HideAndDontSave);
            try
            {
                SceneManager.MoveGameObjectToScene(author, scene);
                author.hideFlags = HideFlags.None;
                author.AddComponent<InspectorTestRig>();
                prefabPath = folder + "/Rig.prefab";
                var prefab = PrefabUtility.SaveAsPrefabAsset(author, prefabPath);
                asset = prefab.GetComponent<InspectorTestRig>();
                instance = ((GameObject)PrefabUtility.InstantiatePrefab(prefab, scene)).GetComponent<InspectorTestRig>();
            }
            finally { Object.DestroyImmediate(author); }
            Assert.That(InspectorLayoutStore.Load(asset), Is.Null, "A pre-existing layout is outside the fixture.");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (!string.IsNullOrEmpty(layoutGuid))
                {
                    var path = AssetDatabase.GUIDToAssetPath(layoutGuid);
                    if (!string.IsNullOrEmpty(path)) Assert.That(AssetDatabase.DeleteAsset(path), Is.True);
                }
                if (scene.IsValid()) EditorSceneManager.ClosePreviewScene(scene);
                if (!string.IsNullOrEmpty(folderGuid) && AssetDatabase.GUIDToAssetPath(folderGuid) == folder)
                    Assert.That(AssetDatabase.DeleteAsset(folder), Is.True);
            }
            finally
            {
                InspectorWorkbench.SetEnabled(oldGate);
                layoutGuid = folderGuid = null;
            }
        }

        private static InspectorDisplay Pad() => new()
        {
            widget = InspectorWidget.Position, minimum = -2, maximum = 3,
            minimumY = -4, maximumY = 1, tone = InspectorTone.Cyan, unit = "m"
        };

        [Test]
        public void AssetAndInstanceShareAuthoredLayoutWithoutPrefabEdits()
        {
            var bytes = File.ReadAllBytes(prefabPath);
            using var session = new InspectorWorkbenchSession();
            session.Open(asset);
            Assert.That(session.IsComponent);
            Assert.That(session.Draft, Is.Null);
            Assert.That(session.Data.targetObject, Is.EqualTo(asset));
            var script = InspectorTargets.Script(asset);
            Assert.That(script, Is.EqualTo(InspectorTargets.Script(instance)));
            var draft = ScriptableObject.CreateInstance<ConfigFormLayout>();
            try
            {
                draft.targetScript = script;
                using var field = session.Data.FindProperty("aim");
                draft.groups.Add(new ConfigFormGroup { label = "Aim", fields = {
                    new ConfigFormSlot { path = "aim", label = "Aim position", signature = field.propertyType+":"+field.type, display = Pad() }
                }});
                var saved = InspectorLayoutStore.SaveTemplate(draft, null, null);
                layoutGuid = InspectorLayoutStore.TemplateIdentity(saved);
                session.Open(instance);
                Assert.That(session.Draft, Is.Null);
                Assert.That(InspectorLayoutStore.Load(instance), Is.EqualTo(saved));
                var editor = UnityEditor.Editor.CreateEditor(instance);
                try
                {
                    var plan = ConfigFormInspectorPlan.Create(editor, false);
                    Assert.That(plan.Template, Is.EqualTo(saved));
                    Assert.That(plan.Groups[0].fields[0].display.widget, Is.EqualTo(InspectorWidget.Position));
                }
                finally { Object.DestroyImmediate(editor); }
            }
            finally { Object.DestroyImmediate(draft); }
            Assert.That(File.ReadAllBytes(prefabPath), Is.EqualTo(bytes));
            using var live = new SerializedObject(instance);
            using var aim = live.FindProperty("aim");
            Assert.That(aim.prefabOverride, Is.False);
        }

        [Test]
        public void OdinKeepsSingletonLayoutMembersAndRestoresTheNativeResolvers()
        {
            // Resolve the optional integration at runtime so this assembly still runs in projects without Odin.
            var odinType = Type.GetType("Sirenix.OdinInspector.Editor.OdinEditor, Sirenix.OdinInspector.Editor");
            if (odinType == null) Assert.Ignore("Odin is not installed in this project.");
            var bridgeType = Type.GetType("ZeroEngine.Inspector.OdinConfigFormBridge, ZeroEngine.Inspector.Odin.Editor", true);
            var draft = ScriptableObject.CreateInstance<ConfigFormLayout>();
            var editor = UnityEditor.Editor.CreateEditor(instance,odinType);
            try
            {
                draft.targetScript = MonoScript.FromMonoBehaviour(instance);
                ConfigFormSlot Slot(string path)
                {
                    using var value = editor.serializedObject.FindProperty(path);
                    return new ConfigFormSlot {path=path,signature=value.propertyType+":"+value.type};
                }
                var aim = Slot(nameof(InspectorTestRig.aim));
                var link = Slot(nameof(InspectorTestRig.linkedProfile));
                link.pinned = true;
                link.linkInSummary = true;
                draft.groups.Add(new ConfigFormGroup {label="Movement",fields={aim}});
                draft.groups.Add(new ConfigFormGroup {label="References",fields={link}});
                var saved = InspectorLayoutStore.SaveTemplate(draft,null,null);
                layoutGuid = InspectorLayoutStore.TemplateIdentity(saved);

                var tree = odinType.GetProperty("Tree").GetValue(editor);
                var attributes = tree.GetType().GetProperty("AttributeProcessorLocator");
                var resolvers = tree.GetType().GetProperty("PropertyResolverLocator");
                var originalAttributes = attributes.GetValue(tree);
                var originalResolver = resolvers.GetValue(tree);

                void CheckMembers(string expectedFirst,string expectedSecond)
                {
                    var plan = ConfigFormInspectorPlan.Create(editor,false);
                    const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                    using (var binding=(IDisposable)Activator.CreateInstance(bridgeType,flags,null,new object[]{editor,plan},null))
                    {
                        var root=tree.GetType().GetProperty("RootProperty").GetValue(tree);
                        var children=(System.Collections.IEnumerable)root.GetType().GetProperty("Children").GetValue(root);
                        var names=children.Cast<object>().Select(p=>(string)p.GetType().GetProperty("Name").GetValue(p)).ToArray();
                        Assert.That(names.Take(2),Is.EqualTo(new[]{expectedFirst,expectedSecond}));
                        Assert.That(names,Does.Contain(nameof(InspectorTestRig.authoredRange)));
                        Assert.That(names,Does.Contain(nameof(InspectorTestRig.enabledBeam)));

                        var findType = bridgeType.Assembly.GetType("ZeroEngine.Inspector.ConfigFormInspectorFind", true);
                        using var find = (IDisposable)Activator.CreateInstance(findType, flags, null, new[]{tree}, null);
                        var filter = findType.GetMethod("SetFilter", flags);
                        var build = findType.GetMethod("Plan", flags);
                        var count = findType.GetProperty("MatchCount", flags);
                        filter.Invoke(find, new object[]{"aim", ""});
                        build.Invoke(find, new object[]{null, null});
                        Assert.That(count.GetValue(find), Is.EqualTo(1));
                        filter.Invoke(find, new object[]{"aim", "常用参数"});
                        build.Invoke(find, new object[]{null, null});
                        Assert.That(count.GetValue(find), Is.EqualTo(0));
                        filter.Invoke(find, new object[]{"", ""});
                        Assert.That(findType.GetProperty("Active", flags).GetValue(find), Is.False);
                    }
                    Assert.That(attributes.GetValue(tree),Is.SameAs(originalAttributes));
                    Assert.That(resolvers.GetValue(tree),Is.SameAs(originalResolver));
                }
                CheckMembers("#__ZEInspectorCommon","#Movement");
                string baseline = EditorJsonUtility.ToJson(saved);
                link.pinned = false;
                InspectorLayoutStore.SaveTemplate(draft,layoutGuid,baseline);
                CheckMembers("#Movement","#References");
            }
            finally { if (editor) Object.DestroyImmediate(editor); Object.DestroyImmediate(draft); }
        }

        [Test]
        public void NativeCommitMakesOneUndoableOverrideAndLeavesThePrefabSourceAlone()
        {
            var original = instance.aim;
            var bytes = File.ReadAllBytes(prefabPath);
            using var so = new SerializedObject(instance);
            using var aim = so.FindProperty("aim");
            var binding = InspectorFieldBinding.Create(aim, typeof(InspectorTestRig).GetField("aim"), Pad());
            Assert.That(binding, Is.Not.Null);
            Undo.IncrementCurrentGroup();
            Assert.That(binding.Commit(aim, original, new Vector2(2f, -.75f)), Is.True);
            so.ApplyModifiedProperties();
            Undo.FlushUndoRecordObjects();
            so.Update();
            Assert.That(aim.prefabOverride, Is.True);
            Assert.That(asset.aim, Is.EqualTo(original));
            Undo.PerformUndo();
            so.Update();
            Assert.That(aim.vector2Value, Is.EqualTo(original));
            Assert.That(aim.prefabOverride, Is.False);
            Assert.That(File.ReadAllBytes(prefabPath), Is.EqualTo(bytes));
        }

        [Test]
        public void CatalogOffersBothVectorInterpretationsAndProtectsCustomOrMixedMembers()
        {
            using var so = new SerializedObject(instance);
            using var aim = so.FindProperty("aim");
            var member = typeof(InspectorTestRig).GetField("aim");
            Assert.That(InspectorWidgetCatalog.Options(aim, member), Is.EqualTo(new[] { InspectorWidget.Default, InspectorWidget.Interval, InspectorWidget.Position }));
            using var custom = so.FindProperty("authoredRange");
            Assert.That(InspectorWidgetCatalog.Options(custom, typeof(InspectorTestRig).GetField("authoredRange")), Is.EqualTo(new[] { InspectorWidget.Default }));
            using var multi = new SerializedObject(new Object[] { asset, instance });
            using var mixed = multi.FindProperty("aim");
            Assert.That(InspectorFieldBinding.Create(mixed, member, Pad()), Is.Null);
            var binding = InspectorFieldBinding.Create(aim, member, Pad());
            Assert.That(binding.Commit(aim, Vector2.zero, Vector2.one), Is.False, "Reject a stale native edit.");
            Assert.That(binding.Commit(aim, instance.aim, 5f), Is.False);
            Assert.That(so.hasModifiedProperties, Is.False);
            object staged = null;
            Assert.That(binding.Commit(aim, instance.aim, new Vector2(4f, -5f), value => staged = value));
            Assert.That(staged, Is.EqualTo(new Vector2(4f, -5f)), "Typed values may exceed the visual scale.");
            Assert.That(so.hasModifiedProperties, Is.False, "The host callback owns this change.");
        }

        [Test]
        public void PositionPadUsesIndependentAxesAndOnlyClampsPointerInput()
        {
            var spec = Pad();
            var plot = new Rect(10, 20, 100, 50);
            Assert.That(InspectorPositionPad.ToValue(plot, new Vector2(-10, -99), spec), Is.EqualTo(new Vector2(-2, 1)));
            Assert.That(InspectorPositionPad.ToValue(plot, new Vector2(180, 150), spec), Is.EqualTo(new Vector2(3, -4)));
            var expected = new Vector2(.5f, -1.5f);
            Assert.That(InspectorPositionPad.ToValue(plot, InspectorPositionPad.ToPixel(plot, expected, spec), spec), Is.EqualTo(expected));
            spec.maximumY = spec.minimumY;
            Assert.That(spec.Valid, Is.False);
        }
    }
}
