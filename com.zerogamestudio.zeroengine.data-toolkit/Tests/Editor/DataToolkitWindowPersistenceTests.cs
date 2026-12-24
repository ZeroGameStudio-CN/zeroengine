using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using ZeroEngine.EditorUI;

namespace ZGS.DataToolkit.Editor.Tests
{
    [TestFixture]
    public sealed class DataToolkitWindowPersistenceTests
    {
        private const string EditorPrefsPrefix = "ZGS_DataToolkitWindowPersistenceTests";

        private string testRoot;
        private string testFolderName;
        private string originalAssetPath;
        private readonly List<DataToolkitWindow> testWindows = new();
        private string tempStateDir;
        private DataToolkitUserStateStore previousStateStore;
        private (string ModuleId, string PanelId)[] previousWorkspaceRoutes;
        private UnityEngine.Object previousSelection;

        private string TestRoot => testRoot;
        private string OriginalAssetPath => originalAssetPath;

        [SetUp]
        public void SetUp()
        {
            previousSelection = Selection.activeObject;
            previousStateStore = DataToolkitUserStateStore.TestOverride;
            previousWorkspaceRoutes = DataToolkitNavigation.SnapshotWorkspaceRoutesForTests();
            tempStateDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ZeDtPersistTest_" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempStateDir);
            DataToolkitUserStateStore.TestOverride = new DataToolkitUserStateStore(System.IO.Path.Combine(tempStateDir, "state.json"));

            testWindows.Clear();
            testFolderName = "__ZGSDataToolkitWindowPersistenceTests_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            testRoot = "Assets/" + testFolderName;
            originalAssetPath = testRoot + "/Selected.asset";
            AssetDatabase.CreateFolder("Assets", testFolderName);
            DeletePersistedSelection();
            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var window in testWindows)
            {
                if (window != null)
                {
                    UnityEngine.Object.DestroyImmediate(window);
                }
            }

            testWindows.Clear();
            DataToolkitUserStateStore.TestOverride = previousStateStore;
            DataToolkitNavigation.RestoreWorkspaceRoutesForTests(previousWorkspaceRoutes);
            Selection.activeObject = previousSelection;

            if (!string.IsNullOrEmpty(testRoot) && AssetDatabase.IsValidFolder(testRoot))
                AssetDatabase.DeleteAsset(testRoot);
            if (!string.IsNullOrEmpty(tempStateDir) && System.IO.Directory.Exists(tempStateDir))
                System.IO.Directory.Delete(tempStateDir, true);
            DeletePersistedSelection();
            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
            LogAssert.ignoreFailingMessages = false;
        }

        [Test]
        public void ProjectSettings_UseConfiguredUiText()
        {
            var uiText = new DataToolkitUiText(
                dataTypes: "数据类型",
                assets: "资产",
                browse: "浏览数据",
                inspector: "资产详情",
                selectAssetPrompt: "从中栏选择一个数据资产。",
                assetSummaryFormat: "{0} 类 / {1}{2} 项资产");
            var settings = new DataToolkitProjectSettings(
                projectId: "LocalizedDataToolkit",
                windowTitle: "数据管理",
                menuPath: "工具/数据管理",
                editorPrefsPrefix: "LocalizedDataToolkit",
                searchRoots: new[] { TestRoot },
                excludedPaths: Array.Empty<string>(),
                uiText: uiText);

            Assert.AreSame(uiText, settings.UiText);
            Assert.AreEqual("数据类型", settings.UiText.DataTypes);
            Assert.AreEqual("资产", settings.UiText.Assets);
            Assert.AreEqual("浏览数据", settings.UiText.Browse);
            Assert.AreEqual("资产详情", settings.UiText.Inspector);
            Assert.AreEqual("从中栏选择一个数据资产。", settings.UiText.SelectAssetPrompt);
            Assert.AreEqual("2 类 / 3+ 项资产", string.Format(settings.UiText.AssetSummaryFormat, 2, 3, "+"));
        }

        [Test]
        public void ReopenedWindow_RestoresSelectedTypeAndAsset()
        {
            CreateTestAsset(OriginalAssetPath);
            var profile = CreateProfile();

            var firstWindow = Track(DataToolkitWindow.OpenIsolatedForTests(profile));
            InvokeWindowMethod(firstWindow, "SelectType", typeof(SelectedToolkitTestData));
            InvokeWindowMethod(firstWindow, "SelectAssetByPath", OriginalAssetPath);
            SetWindowField(firstWindow, "typeColumnScroll", new Vector2(1f, 2f));
            SetWindowField(firstWindow, "assetColumnScroll", new Vector2(3f, 4f));
            SetWindowField(firstWindow, "inspectorScroll", new Vector2(5f, 6f));
            Assert.AreEqual(OriginalAssetPath, EditorPrefs.GetString(EditorPrefsPrefix + "_SelectedAssetPath", string.Empty));
            var selectedAssetGuid = EditorPrefs.GetString(EditorPrefsPrefix + "_SelectedAssetGuid", string.Empty);
            Assert.IsNotEmpty(selectedAssetGuid);
            DestroyTrackedWindow(firstWindow);
            AssetDiscoveryService.ClearCaches();

            var reopenedWindow = Track(DataToolkitWindow.OpenIsolatedForTests(profile));

            Assert.AreEqual(typeof(SelectedToolkitTestData), GetWindowField(reopenedWindow, "selectedType"));
            Assert.AreEqual(OriginalAssetPath, GetWindowField(reopenedWindow, "selectedAssetPath"));
            Assert.AreEqual(OriginalAssetPath, AssetDatabase.GUIDToAssetPath(selectedAssetGuid));
            Assert.AreEqual(new Vector2(1f, 2f), GetWindowField(reopenedWindow, "typeColumnScroll"));
            Assert.AreEqual(new Vector2(3f, 4f), GetWindowField(reopenedWindow, "assetColumnScroll"));
            Assert.AreEqual(new Vector2(5f, 6f), GetWindowField(reopenedWindow, "inspectorScroll"));
        }

        [Test]
        public void BodyLayout_PreservesThreeColumnsAndAddsHorizontalOverflowWhenNarrow()
        {
            var contentWidthMethod = typeof(DataToolkitWindow).GetMethod(
                "ResolveBodyContentWidth",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(contentWidthMethod);

            Assert.AreEqual(378f, (float)contentWidthMethod.Invoke(null, new object[] { 320f }));
            Assert.AreEqual(700f, (float)contentWidthMethod.Invoke(null, new object[] { 700f }));

            var window = Track(DataToolkitWindow.OpenIsolatedForTests(CreateProfile()));
            var layoutMethod = typeof(DataToolkitWindow).GetMethod(
                "CalculateBodyLayoutRects",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(layoutMethod);

            var layout = layoutMethod.Invoke(window, new object[] { new Rect(0f, 0f, 378f, 400f) });
            var layoutType = layout.GetType();
            var typeColumn = (Rect)layoutType.GetProperty("TypeColumn").GetValue(layout);
            var assetColumn = (Rect)layoutType.GetProperty("AssetColumn").GetValue(layout);
            var inspectorColumn = (Rect)layoutType.GetProperty("InspectorColumn").GetValue(layout);

            Assert.AreEqual(64f, typeColumn.width);
            Assert.AreEqual(64f, assetColumn.width);
            Assert.AreEqual(240f, inspectorColumn.width);
        }

        [Test]
        public void EmbeddedWorkspaceRoute_SelectsDiscoveredTypeEvenWhenFiltered()
        {
            CreateTestAsset(OriginalAssetPath);
            var profile = CreateProfile();
            var host = ScriptableObject.CreateInstance<DataToolkitEmbeddedLayoutTestWindow>();
            try
            {
                using var panel = new DataToolkitWorkspacePanel(() => profile);
                EditorPrefs.SetString(profile.Settings.PrefKey("TypeSearch"), "different type");
                panel.Activate(new EditorWorkspacePanelContext(host, "test", "data-manager", (_, _) => false));

                var typeId = typeof(SelectedToolkitTestData).AssemblyQualifiedName;
                Assert.That(panel.TryApplyWorkspaceRoute(typeId), Is.True);
                Assert.That(EditorPrefs.GetString(profile.Settings.PrefKey("SelectedType")), Is.EqualTo(typeId));
                Assert.That(EditorPrefs.GetString(profile.Settings.PrefKey("TypeSearch")), Is.Empty);

                Assert.That(panel.TryApplyWorkspaceRoute("unknown type"), Is.False);
                Assert.That(EditorPrefs.GetString(profile.Settings.PrefKey("SelectedType")), Is.EqualTo(typeId));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void EmbeddedView_IsHiddenAndWorkspacePanelIsPublic()
        {
            var createEmbedded = typeof(DataToolkitWindow).GetMethod(
                "CreateEmbedded",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(createEmbedded);
            var embedded = (DataToolkitWindow)createEmbedded.Invoke(
                null,
                new object[] { CreateProfile(), (Action)(() => { }) });
            try
            {
                Assert.AreEqual(HideFlags.HideAndDontSave, embedded.hideFlags);
                Assert.AreEqual(true, GetWindowField(embedded, "embeddedHost"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(embedded);
            }

            var panelType = typeof(DataToolkitWindow).Assembly.GetType("ZGS.DataToolkit.Editor.DataToolkitWorkspacePanel");
            Assert.NotNull(panelType);
            Assert.IsTrue(panelType.IsPublic);
            Assert.IsTrue(panelType.GetInterfaces().Any(type => type.FullName == "ZeroEngine.EditorUI.IEditorWorkspacePanel"));
            Assert.IsTrue(panelType.GetInterfaces().Any(type => type.FullName == "ZeroEngine.EditorUI.IEditorWorkspaceFullWidthPanel"));
            Assert.NotNull(panelType.GetConstructor(new[] { typeof(Func<DataToolkitProjectProfile>) }));
        }

        [Test]
        public void LayoutRestoredWindow_RebindsSerializedProjectIdWhenProfileRegistersLater()
        {
            var projectId = "LateRegisteredDataToolkitProject_" + Guid.NewGuid().ToString("N");
            var isolatedDefaultPrefix = "ZGS_IsolatedDefault_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var previousDefaultFactory = DataToolkitProjectRegistry.SnapshotDefaultProfileFactoryForTests();
            DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(() =>
                new DataToolkitProjectProfile(CreateSettings(
                    "IsolatedDefaultProject",
                    "Isolated Default Data Manager",
                    isolatedDefaultPrefix)));

            var window = Track(DataToolkitWindow.CreateUninitializedForTests());
            try
            {
                SetWindowField(window, "serializedProjectId", projectId);

                InvokeWindowMethod(window, "InitializeFromSerializedProjectId");

                Assert.AreNotEqual(projectId, GetWindowContext(window).Settings.ProjectId);
                Assert.AreEqual(projectId, GetWindowField(window, "serializedProjectId"));

                DataToolkitProjectRegistry.Register(
                    projectId,
                    () => new DataToolkitProjectProfile(CreateSettings(
                        projectId,
                        "Late Registered Data Manager",
                        "ZGS_LateRegisteredDataToolkitProject")));

                InvokeWindowMethod(window, "RestoreRegisteredProfileForSerializedProjectId");

                Assert.AreEqual(projectId, GetWindowContext(window).Settings.ProjectId);
                Assert.AreEqual(projectId, GetWindowField(window, "serializedProjectId"));
            }
            finally
            {
                DataToolkitProjectRegistry.UnregisterForTests(projectId);
                DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(previousDefaultFactory);
                DestroyTrackedWindow(window);
                DeletePersistedSelectionForPrefix(isolatedDefaultPrefix);
                DeletePersistedSelectionForPrefix("ZGS_LateRegisteredDataToolkitProject");
            }
        }

        [Test]
        public void OpenIsolatedForTests_DoesNotMutateDefaultProfileEditorPrefs()
        {
            var sentinelPrefix = "ZGS_DefaultSentinel_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var previousDefaultFactory = DataToolkitProjectRegistry.SnapshotDefaultProfileFactoryForTests();
            try
            {
                DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(() =>
                    new DataToolkitProjectProfile(CreateSettings(
                        "DefaultSentinelProject",
                        "Default Sentinel",
                        sentinelPrefix)));

                EditorPrefs.SetString(sentinelPrefix + "_SelectedType", "NonExistent.SentinelType, Assembly-CSharp");
                EditorPrefs.SetString(sentinelPrefix + "_SelectedAssetPath", "Assets/Sentinel/KeepMe.asset");
                EditorPrefs.SetString(sentinelPrefix + "_AssetSearch", "keep-search");

                var testWindow = Track(DataToolkitWindow.OpenIsolatedForTests(new DataToolkitProjectProfile(CreateSettings())));
                Assert.IsNotNull(testWindow);
                Assert.AreEqual("NonExistent.SentinelType, Assembly-CSharp", EditorPrefs.GetString(sentinelPrefix + "_SelectedType"));
                Assert.AreEqual("Assets/Sentinel/KeepMe.asset", EditorPrefs.GetString(sentinelPrefix + "_SelectedAssetPath"));
                Assert.AreEqual("keep-search", EditorPrefs.GetString(sentinelPrefix + "_AssetSearch"));
            }
            finally
            {
                DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(previousDefaultFactory);
                DeletePersistedSelectionForPrefix(sentinelPrefix);
            }
        }

        [Test]
        public void ToolbarProviderException_IsLoggedOnceAndProviderIsDisabled()
        {
            LogAssert.Expect(
                LogType.Exception,
                new Regex(ThrowingToolbarProvider.ExceptionMessage));
            var provider = new ThrowingToolbarProvider();
            var profile = new DataToolkitProjectProfile(
                CreateSettings(),
                toolbarProviders: new[] { provider });
            var window = Track(DataToolkitWindow.OpenIsolatedForTests(profile));

            var messages = new List<string>();
            void HandleLog(string condition, string stackTrace, LogType type)
            {
                if (condition.Contains(ThrowingToolbarProvider.ExceptionMessage))
                {
                    messages.Add(condition);
                }
            }

            Application.logMessageReceived += HandleLog;
            try
            {
                InvokeWindowMethod(window, "GetVisibleToolbarProviders");
                InvokeWindowMethod(window, "GetVisibleToolbarProviders");
            }
            finally
            {
                Application.logMessageReceived -= HandleLog;
            }

            Assert.AreEqual(1, messages.Count);
        }

        [Test]
        public void SelectableRows_UseMeasuredCountWidthAndPrioritizeFullTitle()
        {
            var countWidthMethod = typeof(DataToolkitWindow).GetMethod(
                "ResolveSelectableRowCountWidth",
                BindingFlags.Static | BindingFlags.NonPublic);
            var showCountMethod = typeof(DataToolkitWindow).GetMethod(
                "ShouldShowSelectableRowCount",
                BindingFlags.Static | BindingFlags.NonPublic);
            var titleRectMethod = typeof(DataToolkitWindow).GetMethod(
                "BuildSelectableRowTitleRect",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(countWidthMethod);
            Assert.NotNull(showCountMethod);
            Assert.NotNull(titleRectMethod);

            var rowRect = new Rect(10f, 20f, 240f, 24f);
            var compactCountWidth = (float)countWidthMethod.Invoke(null, new object[] { 7f });
            var showCompactCount = (bool)showCountMethod.Invoke(
                null,
                new object[] { rowRect.width, 80f, compactCountWidth, true });
            var titleRectWithCount = (Rect)titleRectMethod.Invoke(
                null,
                new object[] { rowRect, showCompactCount, compactCountWidth });
            var showCountInNarrowRow = (bool)showCountMethod.Invoke(
                null,
                new object[] { 80f, 68f, compactCountWidth, true });
            var titleRectWithoutCount = (Rect)titleRectMethod.Invoke(
                null,
                new object[] { new Rect(10f, 20f, 80f, 24f), showCountInNarrowRow, compactCountWidth });

            Assert.AreEqual(16f, compactCountWidth);
            Assert.IsTrue(showCompactCount);
            Assert.AreEqual(rowRect.width - 12f - 6f - compactCountWidth, titleRectWithCount.width);
            Assert.IsFalse(showCountInNarrowRow);
            Assert.AreEqual(68f, titleRectWithoutCount.width);
        }

        [Test]
        public void SelectableRowTooltip_PreservesFullTitleAndCountWhenCountIsHidden()
        {
            var method = typeof(DataToolkitWindow).GetMethod(
                "BuildSelectableRowTooltip",
                BindingFlags.Static | BindingFlags.NonPublic);
            Assert.NotNull(method);

            Assert.AreEqual("ClassData · 9", method.Invoke(null, new object[] { "ClassData", "9" }));
            Assert.AreEqual("ClassData", method.Invoke(null, new object[] { "ClassData", string.Empty }));
        }

        private DataToolkitProjectProfile CreateProfile()
        {
            return new DataToolkitProjectProfile(CreateSettings());
        }

        private DataToolkitWindow Track(DataToolkitWindow window)
        {
            testWindows.Add(window);
            return window;
        }

        private void DestroyTrackedWindow(DataToolkitWindow window)
        {
            testWindows.Remove(window);
            if (window != null)
            {
                UnityEngine.Object.DestroyImmediate(window);
            }
        }

        private DataToolkitProjectSettings CreateSettings()
        {
            return CreateSettings(
                "DataToolkitWindowPersistenceTests",
                "Data Toolkit Test Window",
                EditorPrefsPrefix);
        }

        private DataToolkitProjectSettings CreateSettings(string projectId, string windowTitle, string editorPrefsPrefix)
        {
            return new DataToolkitProjectSettings(
                projectId: projectId,
                windowTitle: windowTitle,
                menuPath: "Window/Data Toolkit Test",
                editorPrefsPrefix: editorPrefsPrefix,
                searchRoots: new[] { TestRoot },
                excludedPaths: Array.Empty<string>());
        }

        private static void CreateTestAsset(string path)
        {
            var asset = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssetIfDirty(asset);
        }

        private static void DeletePersistedSelection()
        {
            DeletePersistedSelectionForPrefix(EditorPrefsPrefix);
        }

        private static void DeletePersistedSelectionForPrefix(string prefix)
        {
            EditorPrefs.DeleteKey(prefix + "_SelectedType");
            EditorPrefs.DeleteKey(prefix + "_SelectedAssetGuid");
            EditorPrefs.DeleteKey(prefix + "_SelectedAssetPath");
            EditorPrefs.DeleteKey(prefix + "_TypeSearch");
            EditorPrefs.DeleteKey(prefix + "_AssetSearch");
            EditorPrefs.DeleteKey(prefix + "_TypeScrollX");
            EditorPrefs.DeleteKey(prefix + "_TypeScrollY");
            EditorPrefs.DeleteKey(prefix + "_AssetScrollX");
            EditorPrefs.DeleteKey(prefix + "_AssetScrollY");
            EditorPrefs.DeleteKey(prefix + "_InspectorScrollX");
            EditorPrefs.DeleteKey(prefix + "_InspectorScrollY");
            EditorPrefs.DeleteKey(prefix + "_BodyScrollX");
        }

        private static object InvokeWindowMethod(DataToolkitWindow window, string methodName, params object[] arguments)
        {
            var method = typeof(DataToolkitWindow).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method, $"{methodName} should exist on DataToolkitWindow.");
            return method.Invoke(window, arguments);
        }

        private static object GetWindowField(DataToolkitWindow window, string fieldName)
        {
            var field = typeof(DataToolkitWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, $"{fieldName} should exist on DataToolkitWindow.");
            return field.GetValue(window);
        }

        private static void SetWindowField(DataToolkitWindow window, string fieldName, object value)
        {
            var field = typeof(DataToolkitWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field, $"{fieldName} should exist on DataToolkitWindow.");
            field.SetValue(window, value);
        }

        private static DataToolkitContext GetWindowContext(DataToolkitWindow window)
        {
            return (DataToolkitContext)GetWindowField(window, "context");
        }

        private sealed class ThrowingToolbarProvider : IDataToolkitToolbarProvider
        {
            public const string ExceptionMessage = "Toolbar failure for persistence tests";

            public int Order => 0;

            public bool IsVisible(DataToolkitContext context)
            {
                throw new InvalidOperationException(ExceptionMessage);
            }

            public void DrawToolbar(DataToolkitContext context)
            {
            }
        }
    }

}
