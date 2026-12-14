using System;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI.Toolkit;

namespace ZeroEngine.Inspector.Tests
{
    // Public proposal contract and the existing serialized write/Undo path must remain consistent.
    public sealed class InspectorReviewTests
    {
        private string folder, guid;
        private bool enabled;
        private ConfigFormsTestConfiguration first, second;
        private IDisposable left, right;

        [SetUp]
        public void Setup()
        {
            if (InspectorReview.Current != null) Assert.Ignore("A local user is reviewing a pending proposal.");
            enabled = InspectorWorkbench.Enabled;
            InspectorWorkbench.SetEnabled(true);
            guid = AssetDatabase.CreateFolder("Assets", "Review_" + Guid.NewGuid().ToString("N"));
            folder = AssetDatabase.GUIDToAssetPath(guid);
            first = Create("First", .50f);
            second = Create("Second", .15f);
            left = InspectorReview.Register(first, folder, "First-" + guid, "cooldown", InspectorFieldOrigin.Authored, "Original");
            right = InspectorReview.Register(second, folder, "Second-" + guid, "cooldown", InspectorFieldOrigin.Authored, "Original");
        }

        private ConfigFormsTestConfiguration Create(string name, float value)
        {
            var item = ScriptableObject.CreateInstance<ConfigFormsTestConfiguration>();
            item.cooldown = value;
            AssetDatabase.CreateAsset(item, folder + "/" + name + ".asset");
            AssetDatabase.SaveAssetIfDirty(item);
            return item;
        }


        private static void Suspend(ScriptableObject asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            ConfigFormWriteGuard.Protect(AssetDatabase.AssetPathToGUID(path), path, "Test backup\n" + path);
        }

        [Test]
        public void WriteGuardFollowsGuidWithoutBlockingTheNextOwnerOfThePath()
        {
            string path = AssetDatabase.GetAssetPath(second);
            Suspend(second);
            Assert.AreEqual("", AssetDatabase.MoveAsset(path, folder + "/Moved.asset"));
            var replacement = Create("Second", .19f);
            Assert.AreEqual(path, AssetDatabase.GetAssetPath(replacement));
            Assert.IsNull(ConfigFormWriteGuard.Find(replacement));
            Assert.IsNull(ConfigFormWriteGuard.Find(first));
            Assert.Throws<InvalidOperationException>(() => ConfigFormWriteGuard.RequireWritable(second));
            Assert.True(ConfigFormAssetWrite.Commit("New asset", new ScriptableObject[] { replacement },
                () => { replacement.cooldown = .26f; return true; }));
            Assert.AreEqual(.26f, replacement.cooldown);
            Assert.AreEqual(.15f, second.cooldown);
        }

        [Test]
        public void RecoveryNoticeStaysWithItsSelectionAndBlocksAWholeMultiAssetWrite()
        {
            Suspend(second);
            var window = ScriptableObject.CreateInstance<ConfigFormWindow>();
            try
            {
                window.CreateGUI();
                window.OpenSample(second);
                Assert.NotNull(window.rootVisualElement.Q("recovery-notice"));
                window.OpenSample(first);
                Assert.IsNull(window.rootVisualElement.Q("recovery-notice"));
                bool edited = false;
                Assert.Throws<InvalidOperationException>(() => ConfigFormAssetWrite.Commit("Blocked peer",
                    new ScriptableObject[] { first, second }, () => edited = true));
                Assert.False(edited);
                Assert.AreEqual(.50f, first.cooldown);
            }
            finally { UnityEngine.Object.DestroyImmediate(window); }
        }

        [Test]
        public void ProposalShowsOneLocalDiagnosticAndRemoteDraftOmitsIt()
        {
            var target = Target;
            var plan = InspectorReview.Draft(target.fingerprint, "0.15", "0.25");
            var window = ScriptableObject.CreateInstance<InspectorProposalWindow>();
            try
            {
                Suspend(second);
                window.CreateGUI();
                Assert.False(window.rootVisualElement.Q<Button>("proposal-apply").enabledSelf);
                window.Decide(plan.id, true);
                Assert.AreEqual(1, window.rootVisualElement.Query("recovery-notice").ToList().Count);
                var detail = window.rootVisualElement.Q<Label>("recovery-diagnostic");
                Assert.AreEqual("Test backup\n" + AssetDatabase.GetAssetPath(second), detail.text);
                Assert.NotNull(window.rootVisualElement.Q<Button>("recovery-copy"));
                Assert.AreEqual(.15f, second.cooldown);
                InspectorReview.Reject(plan.id);
                var refusal = Assert.Throws<InvalidOperationException>(() =>
                    InspectorReview.Draft(target.fingerprint, "0.15", "0.25"));
                StringAssert.DoesNotContain(folder, refusal.Message);
                StringAssert.DoesNotContain("Test backup", refusal.Message);
            }
            finally
            {
                InspectorReview.Reject(plan.id);
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void OldButtonCannotAcceptOrDiscardAReplacement()
        {
            var original = InspectorReview.Draft(Target.fingerprint, "0.15", "0.25");
            var window = ScriptableObject.CreateInstance<InspectorProposalWindow>();
            try
            {
                window.CreateGUI();
                InspectorReview.Reject(original.id);
                var next = InspectorReview.Draft(Target.fingerprint, "0.15", "0.75");
                window.Decide(original.id, true);
                Assert.That(InspectorReview.Current.id, Is.EqualTo(next.id));
                Assert.That(second.cooldown, Is.EqualTo(.15f));
                window.CreateGUI();
                window.Decide(original.id, false);
                Assert.That(InspectorReview.Current.id, Is.EqualTo(next.id));
                window.Decide(next.id, true);
                Assert.That(InspectorReview.Current, Is.Null);
                Assert.That(second.cooldown, Is.EqualTo(.75f));
                Undo.PerformUndo();
                Assert.That(second.cooldown, Is.EqualTo(.15f));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        [Test]
        public void DisablingEndsTheDraftButKeepsAnExplicitRegistrationUntilRevoked()
        {
            var old = InspectorReview.Draft(Target.fingerprint, "0.15", "0.25");
            InspectorWorkbench.SetEnabled(false);
            Assert.IsFalse(InspectorReview.HasPendingProposal);
            InspectorWorkbench.SetEnabled(true);
            var next = InspectorReview.Draft(Target.fingerprint, "0.15", "0.35");
            Assert.AreNotEqual(old.id, next.id);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(old.id));
            Assert.AreEqual(next.id, InspectorReview.Current.id);
            right.Dispose();
            Assert.IsFalse(InspectorReview.HasPendingProposal);
            Assert.AreEqual(0.15f, second.cooldown);
        }

        [Test]
        public void PostSaveCheckFailureRestoresFileAndMemoryBeforeReturning()
        {
            string path = AssetDatabase.GetAssetPath(second);
            byte[] before = File.ReadAllBytes(path);
            int checks = 0;
            bool reachedDisk = false;
            var failure = Assert.Throws<InvalidOperationException>(() => ConfigFormAssetWrite.Commit(
                "Check isolated recovery", new ScriptableObject[] { second },
                () => { second.cooldown = .85f; return true; },
                () =>
                {
                    if (++checks == 2)
                    {
                        reachedDisk = !before.SequenceEqual(File.ReadAllBytes(path));
                        throw new InvalidOperationException("injected post-save failure");
                    }
                }));
            Assert.That(failure.Message, Does.Contain("injected post-save failure"));
            Assert.IsTrue(reachedDisk);
            Assert.That(second.cooldown, Is.EqualTo(.15f));
            Assert.IsFalse(EditorUtility.IsDirty(second));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.That(AssetDatabase.LoadAssetAtPath<ConfigFormsTestConfiguration>(path).cooldown, Is.EqualTo(.15f));
        }

        [Test]
        public void ChangesToOneAssetMustShareOneSourceSnapshot()
        {
            var changes = ConfigFormChangeReview.Create(second);
            var fields = ConfigFormChangeReview.FieldsForReview(second);
            var firstEdit = ConfigFormChangeReview.Draft(second, fields.Single(x => x.Path == "cooldown"), "0.25");
            var nextEdit = ConfigFormChangeReview.Draft(second, fields.Single(x => x.Path == "keep"), "11");
            changes.changes.Add(firstEdit);
            changes.changes.Add(nextEdit);
            Assert.IsNull(ConfigFormChangeReview.Validate(changes));
            nextEdit.sourceFileStamp = "different";
            Assert.That(ConfigFormChangeReview.Validate(changes), Does.Contain("不同版本"));
            Assert.Throws<InvalidOperationException>(() => ConfigFormChangeReview.Apply(changes));
            Assert.That(second.keep, Is.EqualTo(9));
            Assert.That(second.cooldown, Is.EqualTo(.15f));
        }

        [Test]
        public void ViewingAnUnorderedIntervalDoesNotNormalizeOrClampTheAsset()
        {
            using var data = new SerializedObject(second);
            using var property = data.FindProperty("interval");
            property.vector2Value = new Vector2(120f, -3f);
            var before = File.ReadAllBytes(AssetDatabase.GetAssetPath(second));
            var binding = InspectorFieldBinding.Create(property, second.GetType().GetField("interval"),
                new InspectorDisplay { widget = InspectorWidget.Interval, minimum = 0, maximum = 90 });
            var control = binding.Native(data, "Interval");
            Assert.IsNull(control.Q<IMGUIContainer>());
            Assert.AreEqual(120f, control.Q<FloatField>("low").value);
            Assert.AreEqual(-3f, control.Q<FloatField>("high").value);
            Assert.AreEqual(new Vector2(0, 90), control.Q<MinMaxSlider>().value);
            Assert.IsFalse(control.Q<MinMaxSlider>().enabledSelf);
            Assert.AreEqual(new Vector2(120f, -3f), property.vector2Value);
            Assert.That(File.ReadAllBytes(AssetDatabase.GetAssetPath(second)), Is.EqualTo(before));
        }

        [Test]
        public void SameValueMultiSelectionCannotOptIntoSingleTargetControls()
        {
            using var data = new SerializedObject(new UnityEngine.Object[] { first, second });
            using var field = data.FindProperty("keep");
            Assert.IsTrue(data.isEditingMultipleObjects);
            Assert.IsFalse(field.hasMultipleDifferentValues);
            var binding = InspectorFieldBinding.Create(field, first.GetType().GetField("keep"),
                new InspectorDisplay { widget = InspectorWidget.Meter, minimum = 0, maximum = 12 });
            Assert.IsNull(binding);
        }

        [Test]
        public void RejectedByValidationKeepsTheDraftReadableButBlocksReplayingIt()
        {
            string path = AssetDatabase.GetAssetPath(second);
            byte[] original = File.ReadAllBytes(path);
            var proposal = InspectorReview.Draft(Target.fingerprint, "0.15", "0.85");
            second.limitDuringSave = true;
            try
            {
                Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(proposal.id));
                Assert.That(InspectorReview.Current.id, Is.EqualTo(proposal.id));
                Assert.That(InspectorReview.Check(proposal.id), Does.Contain("中断"));
                Assert.That(second.cooldown, Is.EqualTo(.15f));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            }
            finally { second.limitDuringSave = false; }
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(proposal.id));
            InspectorReview.Reject(proposal.id);
            Assert.IsFalse(InspectorReview.HasPendingProposal);
        }

        [Test]
        public void FailedFinalizerRollsBackEachAssetAndLeavesOtherEditsUntouched()
        {
            var third = Create("Unrelated", .4f);
            string otherPath = AssetDatabase.GetAssetPath(third);
            byte[] otherBytes = File.ReadAllBytes(otherPath);
            third.keep = 32;
            EditorUtility.SetDirty(third);
            Assert.IsTrue(EditorUtility.IsDirty(third));
            string path1 = AssetDatabase.GetAssetPath(first), path2 = AssetDatabase.GetAssetPath(second);
            byte[] before1 = File.ReadAllBytes(path1), before2 = File.ReadAllBytes(path2);
            bool committed = false, compensated = false;
            var failure = Assert.Throws<InvalidOperationException>(() => ConfigFormAssetWrite.CommitWithFinalizer(
                "Isolated finalizer failure", new ScriptableObject[] { first, second },
                () => { first.cooldown = .8f; second.cooldown = .9f; return true; }, null,
                () =>
                {
                    committed = !before1.SequenceEqual(File.ReadAllBytes(path1)) &&
                                !before2.SequenceEqual(File.ReadAllBytes(path2));
                    throw new InvalidOperationException("injected finalizer failure");
                },
                () => compensated = true));
            Assert.That(failure.Message, Does.Contain("injected finalizer failure"));
            Assert.IsTrue(committed && compensated);
            Assert.That(File.ReadAllBytes(path1), Is.EqualTo(before1));
            Assert.That(File.ReadAllBytes(path2), Is.EqualTo(before2));
            Assert.AreEqual(.50f, first.cooldown);
            Assert.AreEqual(.15f, second.cooldown);
            Assert.IsFalse(EditorUtility.IsDirty(first) || EditorUtility.IsDirty(second));
            Assert.That(third.keep, Is.EqualTo(32));
            Assert.IsTrue(EditorUtility.IsDirty(third));
            Assert.That(File.ReadAllBytes(otherPath), Is.EqualTo(otherBytes));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PartialFieldEditCannotDirtyTheSharedBufferAndAllowsRetry(bool throws)
        {
            using var shared = new SerializedObject(second);
            bool WriteAndFail(SerializedProperty field)
            {
                field.floatValue = .75f;
                if (throws) throw new InvalidOperationException("injected field error");
                return false;
            }
            if (throws)
                Assert.Throws<InvalidOperationException>(() =>
                    InspectorFieldBinding.ApplyIsolated(shared, "cooldown", WriteAndFail));
            else
                Assert.IsFalse(InspectorFieldBinding.ApplyIsolated(shared, "cooldown", WriteAndFail));
            Assert.IsFalse(shared.hasModifiedProperties);
            Assert.IsFalse(EditorUtility.IsDirty(second));
            Assert.AreEqual(.15f, shared.FindProperty("cooldown").floatValue);
            Assert.IsTrue(InspectorFieldBinding.ApplyIsolated(shared, "cooldown", p =>
            {
                p.floatValue = .35f;
                return true;
            }));
            Assert.IsFalse(shared.hasModifiedProperties);
            Assert.AreEqual(.35f, second.cooldown);
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(second.cooldown, Is.EqualTo(.15f));
        }

        [TearDown]
        public void Teardown()
        {
            if (string.IsNullOrEmpty(guid)) return;
            left?.Dispose();
            right?.Dispose();
            if (AssetDatabase.GUIDToAssetPath(guid) == folder && folder.StartsWith("Assets/Review_", StringComparison.Ordinal))
                AssetDatabase.DeleteAsset(folder);
            if (!enabled) InspectorWorkbench.SetEnabled(false);
        }

        private InspectorReviewTarget Target => InspectorReview.Resolve("Second-" + guid).Single();

        [Test]
        public void SameKeyNeedsUniqueFingerprintAndHumanAcceptanceIsSingleUse()
        {
            var both = InspectorReview.Resolve(folder);
            Assert.That(both.Length, Is.EqualTo(2));
            Assert.That(both[0].fingerprint, Is.Not.EqualTo(both[1].fingerprint));
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Draft(folder, "0.15", "0.25"));
            var current = Target;
            string path = AssetDatabase.GetAssetPath(second);
            var bytes = File.ReadAllBytes(path);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Draft(current.fingerprint, "0.5", "0.25"));
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Draft(current.fingerprint, "0.15", "NaN"));
            var plan = InspectorReview.Draft(current.fingerprint, "0.15", "0.25");
            plan.after = "0.75"; // The public result is detached from the approval.
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
            Assert.That(EditorUtility.IsDirty(second), Is.False);
            Assert.That(InspectorReview.Check(plan.id), Is.Null);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Draft(current.fingerprint, "0.15", "0.9"));
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept("another-id"));
            Assert.That(InspectorReview.Accept(plan.id), Is.EqualTo("0.25"));
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(plan.id));
            Assert.That(first.cooldown, Is.EqualTo(.5f));
            Assert.That(second.cooldown, Is.EqualTo(.25f));
            Assert.That(second.keep, Is.EqualTo(9));
            Assert.That(EditorUtility.IsDirty(second), Is.False);
            Assert.That(File.ReadAllBytes(path), Is.Not.EqualTo(bytes));
            Undo.PerformUndo();
            Assert.That(second.cooldown, Is.EqualTo(.15f));
            AssetDatabase.SaveAssetIfDirty(second);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            Assert.That(AssetDatabase.LoadAssetAtPath<ConfigFormsTestConfiguration>(path).cooldown, Is.EqualTo(.15f));
        }

        [Test]
        public void ConcurrentEditToAnotherFieldAndDirtyDataBothStopApproval()
        {
            var proposal = InspectorReview.Draft(Target.fingerprint, "0.15", "0.25");
            second.keep = 88;
            EditorUtility.SetDirty(second);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(proposal.id));
            AssetDatabase.SaveAssetIfDirty(second);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(proposal.id));
            InspectorReview.Reject(proposal.id);
            Assert.That(InspectorReview.Current, Is.Null);
            Assert.That(second.cooldown, Is.EqualTo(.15f));
            Assert.That(second.keep, Is.EqualTo(88));
        }

        [TestCase(InspectorFieldOrigin.Generated)]
        [TestCase(InspectorFieldOrigin.Unknown)]
        public void SourceOwnerCanRevokeAndGeneratedDataCannotBeDrafted(InspectorFieldOrigin origin)
        {
            var proposal = InspectorReview.Draft(Target.fingerprint, "0.15", "0.25");
            right.Dispose();
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(proposal.id));
            using var readOnly = InspectorReview.Register(second, folder, "Second-" + guid, "cooldown", origin, "SourceTable");
            Assert.That(Target.source, Is.EqualTo("SourceTable"));
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Draft(Target.fingerprint, "0.15", "0.25"));
            Assert.That(second.cooldown, Is.EqualTo(.15f));
        }

        [Test]
        public void TurningOffPreviewInvalidatesPendingAndPreventsAccess()
        {
            var proposal = InspectorReview.Draft(Target.fingerprint, "0.15", "0.25");
            InspectorWorkbench.SetEnabled(false);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Resolve(folder));
            InspectorWorkbench.SetEnabled(true);
            Assert.Throws<InvalidOperationException>(() => InspectorReview.Accept(proposal.id));
        }

        [Test]
        public void InspectorWindows_AdoptEditorUi2DesignSystemAndRenderCleanly()
        {
            Assert.That(ConfigFormWindow.LoadStyleSheet(), Is.Not.Null, "ConfigFormWindow.uss should load cleanly.");

            var startWin = ScriptableObject.CreateInstance<InspectorStartWindow>();
            var proposalWin = ScriptableObject.CreateInstance<InspectorProposalWindow>();
            var workbench = ScriptableObject.CreateInstance<ConfigFormWindow>();
            var proposal = InspectorReview.Draft(Target.fingerprint, "0.15", "0.42");
            try
            {
                startWin.CreateGUI();
                Assert.That(startWin.rootVisualElement.ClassListContains(ZeTheme.RootClass), Is.True);
                Assert.That(startWin.rootVisualElement.Q<ZeWindowShell>(), Is.Not.Null);
                Assert.That(startWin.rootVisualElement.Q<ZeSectionCard>(), Is.Not.Null);

                proposalWin.CreateGUI();
                Assert.That(proposalWin.rootVisualElement.ClassListContains(ZeTheme.RootClass), Is.True);
                Assert.That(proposalWin.rootVisualElement.Q<ZeWindowShell>(), Is.Not.Null);
                Assert.That(proposalWin.rootVisualElement.Q<ZeDiffCard>(), Is.Not.Null);

                workbench.CreateGUI();
                workbench.OpenSample(second);
                workbench.ShowMode(arrange: true);
                Assert.That(workbench.rootVisualElement.ClassListContains(ZeTheme.RootClass), Is.True);
                Assert.That(workbench.rootVisualElement.Q("value-search"), Is.Not.Null);
                Assert.That(workbench.rootVisualElement.Q("layout-search"), Is.Not.Null);
                Assert.That(workbench.rootVisualElement.Q<Button>("reload-template")?.text, Is.EqualTo("重载模板"));
                Assert.That(workbench.rootVisualElement.Q<Button>("reload-values")?.text, Is.EqualTo("重载数值"));

                // Verify shortcut modifier precision (I2): Ctrl+Shift+S / Ctrl+Alt+F must NOT match primary shortcuts
                using (var shiftS = KeyDownEvent.GetPooled('\0', KeyCode.S, EventModifiers.Control | EventModifiers.Shift))
                    Assert.That(ConfigFormWindow.IsPrimaryShortcut(shiftS), Is.False);
                using (var altF = KeyDownEvent.GetPooled('\0', KeyCode.F, EventModifiers.Control | EventModifiers.Alt))
                    Assert.That(ConfigFormWindow.IsPrimaryShortcut(altF), Is.False);
                using (var primaryS = KeyDownEvent.GetPooled('\0', KeyCode.S,
                    Application.platform == RuntimePlatform.OSXEditor ? EventModifiers.Command : EventModifiers.Control))
                    Assert.That(ConfigFormWindow.IsPrimaryShortcut(primaryS), Is.True);

                string captureDir = Environment.GetEnvironmentVariable("ZE_INSPECTOR_CAPTURE_DIR");
                if (!string.IsNullOrWhiteSpace(captureDir) && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                {
                    Directory.CreateDirectory(captureDir);
                    CaptureWindow(startWin, Path.Combine(captureDir, "m2-inspector-start-dark.png"), 640, 780, dark: true);
                    CaptureWindow(proposalWin, Path.Combine(captureDir, "m2-inspector-proposal-dark.png"), 640, 680, dark: true);
                    CaptureWindow(workbench, Path.Combine(captureDir, "m2-inspector-workbench-dark.png"), 980, 760, dark: true, assertCompositeInputsWide: true);
                    CaptureWindow(workbench, Path.Combine(captureDir, "m2-inspector-workbench-light.png"), 980, 760, dark: false, assertCompositeInputsWide: true);
                }
            }
            finally
            {
                if (InspectorReview.Current != null) InspectorReview.Reject(proposal.id);
                UnityEngine.Object.DestroyImmediate(startWin);
                UnityEngine.Object.DestroyImmediate(proposalWin);
                UnityEngine.Object.DestroyImmediate(workbench);
            }
        }

        private static void CaptureWindow(EditorWindow window, string outputPath, int width, int height, bool dark, bool assertCompositeInputsWide = false)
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

            var root = window.rootVisualElement;
            root.RemoveFromHierarchy();
            root.style.flexGrow = 1;
            root.style.width = width;
            root.style.height = height;
            ZeTheme.SetTheme(root, dark);
            tree.Add(root);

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
                    for (int i = 0; i < 8; i++)
                    {
                        GL.Clear(true, true, bg);
                        validate.Invoke(panel, null);
                        if (repaint.GetParameters().Length == 0) repaint.Invoke(panel, null);
                        else repaint.Invoke(panel, new object[] { new Event { type = EventType.Repaint, mousePosition = new Vector2(-500, -500) } });
                        render?.Invoke(panel, null);
                    }
                }
                finally { GL.PopMatrix(); }

                if (assertCompositeInputsWide)
                {
                    var compositeInputs = root.Query(className: "unity-composite-field__field").ToList()
                        .Select(f => f.Q(className: "unity-base-text-field__input"))
                        .Where(el => el != null).ToList();
                    Assert.That(compositeInputs.Count, Is.GreaterThanOrEqualTo(2), "Expected Vector2 X/Y inputs.");
                    foreach (var input in compositeInputs)
                        Assert.That(input.worldBound.width, Is.GreaterThanOrEqualTo(32f),
                            $"Composite sub-field input squished: width={input.worldBound.width:0.0}");
                }

                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                Assert.That(tex.GetPixels32().Distinct().Take(18).Count(), Is.GreaterThanOrEqualTo(18), "Rendered frame must not be blank: " + outputPath);
                File.WriteAllBytes(outputPath, tex.EncodeToPNG());
            }
            finally
            {
                root.RemoveFromHierarchy();
                Camera.SetupCurrent(prevCam);
                RenderTexture.active = prevRt;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.DestroyImmediate(tex);
            }
        }
    }
}
