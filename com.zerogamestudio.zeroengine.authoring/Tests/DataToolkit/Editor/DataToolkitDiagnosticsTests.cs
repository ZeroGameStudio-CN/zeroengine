using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace ZGS.DataToolkit.Editor.Tests
{
    [TestFixture]
    public sealed class DataToolkitDiagnosticsTests
    {
        private string testRoot;
        private string testFolderName;
        private string assetPath;
        private string tempStateDir;
        private DataToolkitUserStateStore previousStateStore;
        private UnityEngine.Object previousSelection;

        private string TestRoot => testRoot;
        private string AssetPath => assetPath;

        [SetUp]
        public void SetUp()
        {
            previousSelection = Selection.activeObject;
            previousStateStore = DataToolkitUserStateStore.TestOverride;
            tempStateDir = Path.Combine(Path.GetTempPath(), "ZeDtDiagTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempStateDir);
            DataToolkitUserStateStore.TestOverride = new DataToolkitUserStateStore(Path.Combine(tempStateDir, "state.json"));

            testFolderName = "__ZGSDataToolkitDiagnosticsTests_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            testRoot = "Assets/" + testFolderName;
            assetPath = testRoot + "/Selected.asset";
            AssetDatabase.CreateFolder("Assets", testFolderName);
            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
        }

        [TearDown]
        public void TearDown()
        {
            DataToolkitUserStateStore.TestOverride = previousStateStore;
            Selection.activeObject = previousSelection;
            if (!string.IsNullOrEmpty(testRoot) && AssetDatabase.IsValidFolder(testRoot))
                AssetDatabase.DeleteAsset(testRoot);
            if (!string.IsNullOrEmpty(tempStateDir) && Directory.Exists(tempStateDir))
                Directory.Delete(tempStateDir, true);
            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
        }

        [Test]
        public void BuildReport_WithCustomInspectorProvider_ReportsFirstClassCoverage()
        {
            CreateTestAsset(AssetPath);
            var context = new DataToolkitContext(CreateSettings(DataToolkitDefaultInspectorMode.LazyPreview));
            var report = DataToolkitDiagnosticsService.BuildReport(
                context,
                new IDataToolkitAssetInspectorProvider[] { new SelectedDataInspectorProvider() });

            var info = report.Types.Single(type => type.Type == typeof(SelectedToolkitTestData));

            Assert.AreEqual("DataToolkitDiagnosticsTests", report.ProjectId);
            Assert.AreEqual(1, info.AssetCount);
            Assert.AreEqual(AssetPath, info.SampleAssetPath);
            Assert.AreEqual(DataToolkitInspectorCoverageLevel.FirstClass, info.CoverageLevel);
            StringAssert.Contains("SelectedDataInspectorProvider", info.Reason);
        }

        [Test]
        public void BuildReport_WithoutCustomProvider_UsesDefaultSafePreviewCoverage()
        {
            CreateTestAsset(AssetPath);
            var context = new DataToolkitContext(CreateSettings(DataToolkitDefaultInspectorMode.LazyPreview));

            var report = DataToolkitDiagnosticsService.BuildReport(context, Array.Empty<IDataToolkitAssetInspectorProvider>());
            var info = report.Types.Single(type => type.Type == typeof(SelectedToolkitTestData));

            Assert.GreaterOrEqual(report.TypeCount, 1);
            Assert.GreaterOrEqual(report.AssetCount, 1);
            Assert.GreaterOrEqual(report.SafePreviewCount, 1);
            Assert.AreEqual(DataToolkitInspectorCoverageLevel.SafePreview, info.CoverageLevel);
        }

        [Test]
        public void BuildReport_WithFullInspectorDefault_ReportsNativeInspectorFallbackCoverage()
        {
            CreateTestAsset(AssetPath);
            var context = new DataToolkitContext(CreateSettings(DataToolkitDefaultInspectorMode.FullInspector));

            var report = DataToolkitDiagnosticsService.BuildReport(context, Array.Empty<IDataToolkitAssetInspectorProvider>());
            var info = report.Types.Single(type => type.Type == typeof(SelectedToolkitTestData));

            Assert.GreaterOrEqual(report.TypeCount, 1);
            Assert.GreaterOrEqual(report.AssetCount, 1);
            Assert.GreaterOrEqual(report.NativeInspectorFallbackCount, 1);
            Assert.AreEqual(DataToolkitInspectorCoverageLevel.NativeInspectorFallback, info.CoverageLevel);
            StringAssert.Contains("Unity native inspector", info.Reason);
        }

        [Test]
        public void BuildReport_WithNoAssets_ReportsNoAssetsCoverage()
        {
            var context = new DataToolkitContext(CreateSettings(DataToolkitDefaultInspectorMode.LazyPreview));

            var report = DataToolkitDiagnosticsService.BuildReport(context, Array.Empty<IDataToolkitAssetInspectorProvider>());
            var info = report.Types.Single(type => type.Type == typeof(SelectedToolkitTestData));

            Assert.AreEqual(0, info.AssetCount);
            Assert.AreEqual(DataToolkitInspectorCoverageLevel.NoAssets, info.CoverageLevel);
            StringAssert.Contains("No asset", info.Reason);
        }

        [Test]
        public void BuildReport_WithSubAssetSample_UsesSubAssetForCoverage()
        {
            CreateSubAsset(AssetPath);
            var context = new DataToolkitContext(CreateSettings(DataToolkitDefaultInspectorMode.LazyPreview));

            var report = DataToolkitDiagnosticsService.BuildReport(context, Array.Empty<IDataToolkitAssetInspectorProvider>());
            var info = report.Types.Single(type => type.Type == typeof(SelectedToolkitTestData));

            Assert.AreEqual(1, info.AssetCount);
            Assert.AreEqual(AssetPath, info.SampleAssetPath);
            Assert.AreEqual(DataToolkitInspectorCoverageLevel.SafePreview, info.CoverageLevel);
        }

        [Test]
        public void Discovery_IncludesPackageNativeManageableDataAttribute()
        {
            var types = ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes();

            CollectionAssert.Contains(types.ToArray(), typeof(ToolkitAttributedTestData));
        }

        [Test]
        public void LoadFirstAssetOfType_UsesMainAssetBeforeSubAssetFallback()
        {
            var source = File.ReadAllText("Packages/com.zerogamestudio.zeroengine.authoring/Editor/DataToolkit/Discovery/AssetDiscoveryService.cs");
            var mainLoadIndex = source.IndexOf("var mainAsset = AssetDatabase.LoadAssetAtPath(path, type);", StringComparison.Ordinal);
            var mainReturnIndex = source.IndexOf("if (mainAsset != null)", StringComparison.Ordinal);
            var allAssetsIndex = source.IndexOf("AssetDatabase.LoadAllAssetsAtPath(path)", StringComparison.Ordinal);

            Assert.GreaterOrEqual(mainLoadIndex, 0);
            Assert.Greater(mainReturnIndex, mainLoadIndex);
            Assert.Greater(allAssetsIndex, mainLoadIndex);
        }

        [Test]
        public void GetAssetPathsForType_DoesNotLoadAssetsDuringDiscovery()
        {
            var source = File.ReadAllText("Packages/com.zerogamestudio.zeroengine.authoring/Editor/DataToolkit/Discovery/AssetDiscoveryService.cs");

            StringAssert.DoesNotContain(".Where(path => ContainsAssetOfType(path, type))", source);
        }

        [Test]
        public void Discovery_ExplicitTypesPreserveAttributedTypesAndRemoveDuplicates()
        {
            var settings = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector)
                .WithAdditionalManageableTypes(new[]
                {
                    typeof(ToolkitHostTestData), typeof(ToolkitHostTestData), typeof(SelectedToolkitTestData)
                });

            var types = ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(settings);

            CollectionAssert.Contains(types, typeof(ToolkitHostTestData));
            CollectionAssert.Contains(types, typeof(SelectedToolkitTestData));
            CollectionAssert.Contains(types, typeof(ToolkitAttributedTestData));
            Assert.AreEqual(1, types.Count(type => type == typeof(ToolkitHostTestData)));
            Assert.AreEqual(1, types.Count(type => type == typeof(SelectedToolkitTestData)));
        }

        [Test]
        public void Discovery_ExplicitTypesDoNotLeakAcrossProfilesOrLegacyCalls()
        {
            var original = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector);
            var registered = original.WithAdditionalManageableTypes(new[] { typeof(ToolkitHostTestData) });

            CollectionAssert.Contains(ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(registered), typeof(ToolkitHostTestData));
            CollectionAssert.DoesNotContain(ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(original), typeof(ToolkitHostTestData));
            CollectionAssert.DoesNotContain(ManageableDataTypeDiscovery.GetManageableScriptableObjectTypes(), typeof(ToolkitHostTestData));
        }

        [Test]
        public void ProjectSettings_ExplicitTypesRejectUnsupportedAssetTypes()
        {
            var settings = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector)
                .WithAdditionalManageableTypes(new[]
                {
                    null, typeof(string), typeof(GameObject), typeof(ScriptableObject),
                    typeof(AbstractToolkitTestData), typeof(GenericToolkitTestData<>), typeof(ToolkitHostTestData)
                });

            CollectionAssert.AreEqual(new[] { typeof(ToolkitHostTestData) }, settings.AdditionalManageableTypes);
        }

        [Test]
        public void ProjectSettings_ExplicitRegistrationCopiesItsInputAndKeepsExistingSettings()
        {
            var original = CreateSettings(DataToolkitDefaultInspectorMode.LazyPreview);
            var input = new[] { typeof(ToolkitHostTestData) };
            var registered = original.WithAdditionalManageableTypes(input);
            input[0] = typeof(SelectedToolkitTestData);

            CollectionAssert.AreEqual(new[] { typeof(ToolkitHostTestData) }, registered.AdditionalManageableTypes);
            Assert.IsEmpty(original.AdditionalManageableTypes);
            CollectionAssert.AreEqual(original.SearchRoots, registered.SearchRoots);
            CollectionAssert.AreEqual(original.ExcludedPaths, registered.ExcludedPaths);
            Assert.AreEqual(original.DefaultInspectorMode, registered.DefaultInspectorMode);
            Assert.AreSame(original.UiText, registered.UiText);
            Assert.IsNotNull(typeof(DataToolkitProjectSettings).GetConstructor(new[]
            {
                typeof(string), typeof(string), typeof(string), typeof(string),
                typeof(System.Collections.Generic.IEnumerable<string>), typeof(System.Collections.Generic.IEnumerable<string>),
                typeof(DataToolkitDefaultInspectorMode), typeof(System.Collections.Generic.IEnumerable<DataToolkitSafeInspectorRule>),
                typeof(DataToolkitUiText)
            }), "The original public constructor must remain available to compiled consumers.");
        }

        [Test]
        public void BuildReport_ExplicitTypeUsesNativeInspectorCoverage()
        {
            var unmarkedAsset = ScriptableObject.CreateInstance<UnmarkedToolkitTestData>();
            AssetDatabase.CreateAsset(unmarkedAsset, AssetPath);
            AssetDatabase.SaveAssetIfDirty(unmarkedAsset);
            var settings = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector)
                .WithAdditionalManageableTypes(new[] { typeof(UnmarkedToolkitTestData) });

            var report = DataToolkitDiagnosticsService.BuildReport(
                new DataToolkitContext(settings), Array.Empty<IDataToolkitAssetInspectorProvider>());
            var info = report.Types.Single(type => type.Type == typeof(UnmarkedToolkitTestData));

            Assert.AreEqual(1, info.AssetCount);
            Assert.AreEqual(AssetPath, info.SampleAssetPath);
            Assert.AreEqual(DataToolkitInspectorCoverageLevel.NativeInspectorFallback, info.CoverageLevel);
        }

        [Test]
        public void GetAssetPathsForType_SameProjectIdKeepsDifferentRootsSeparate()
        {
            AssetDatabase.CreateFolder(TestRoot, "Other");
            CreateTestAsset(AssetPath);
            var otherPath = TestRoot + "/Other/Other.asset";
            CreateTestAsset(otherPath);
            var all = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector);
            var scoped = new DataToolkitProjectSettings(
                all.ProjectId, all.WindowTitle, all.MenuPath, all.EditorPrefsPrefix,
                new[] { TestRoot + "/Other" }, Array.Empty<string>());

            CollectionAssert.AreEquivalent(new[] { AssetPath, otherPath }, AssetDiscoveryService.GetAssetPathsForType(typeof(SelectedToolkitTestData), all));
            CollectionAssert.AreEqual(new[] { otherPath }, AssetDiscoveryService.GetAssetPathsForType(typeof(SelectedToolkitTestData), scoped));
        }

        [Test]
        public void GetAssetPathsForType_SameProjectIdKeepsDifferentExclusionsSeparate()
        {
            AssetDatabase.CreateFolder(TestRoot, "Other");
            CreateTestAsset(AssetPath);
            var otherPath = TestRoot + "/Other/Other.asset";
            CreateTestAsset(otherPath);
            var all = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector);
            var scoped = new DataToolkitProjectSettings(
                all.ProjectId, all.WindowTitle, all.MenuPath, all.EditorPrefsPrefix,
                all.SearchRoots, new[] { TestRoot + "/Other" });

            Assert.AreEqual(2, AssetDiscoveryService.GetAssetPathsForType(typeof(SelectedToolkitTestData), all).Length);
            CollectionAssert.AreEqual(new[] { AssetPath }, AssetDiscoveryService.GetAssetPathsForType(typeof(SelectedToolkitTestData), scoped));
        }

        [Test]
        public void EmbeddedView_UsesExplicitTypesInitiallyAndAfterRefreshWithoutOpeningWindow()
        {
            var original = CreateSettings(DataToolkitDefaultInspectorMode.FullInspector);
            var settings = new DataToolkitProjectSettings(
                original.ProjectId, original.WindowTitle, original.MenuPath,
                "ZGS_DataToolkitExplicitTypes_" + Guid.NewGuid().ToString("N"),
                original.SearchRoots, original.ExcludedPaths)
                .WithAdditionalManageableTypes(new[] { typeof(ToolkitHostTestData) });
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
            var create = typeof(DataToolkitWindow).GetMethod("CreateEmbedded", flags);
            var view = (DataToolkitWindow)create.Invoke(null, new object[]
            {
                new DataToolkitProjectProfile(settings), (Action)(() => { })
            });
            try
            {
                var instanceFlags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var typesField = typeof(DataToolkitWindow).GetField("typesToDisplay", instanceFlags);
                CollectionAssert.Contains((Type[])typesField.GetValue(view), typeof(ToolkitHostTestData));
                typeof(DataToolkitWindow).GetMethod("RefreshCaches", instanceFlags).Invoke(view, null);
                CollectionAssert.Contains((Type[])typesField.GetValue(view), typeof(ToolkitHostTestData));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(view);
                foreach (var suffix in new[]
                {
                    "SelectedType", "SelectedAssetGuid", "SelectedAssetPath", "TypeSearch", "AssetSearch",
                    "TypeScrollX", "TypeScrollY", "AssetScrollX", "AssetScrollY", "InspectorScrollX", "InspectorScrollY",
                    "BodyScrollX", "TypeColumnWidth", "AssetColumnWidth"
                })
                {
                    EditorPrefs.DeleteKey(settings.PrefKey(suffix));
                }
            }
        }

        private DataToolkitProjectSettings CreateSettings(DataToolkitDefaultInspectorMode inspectorMode)
        {
            return new DataToolkitProjectSettings(
                projectId: "DataToolkitDiagnosticsTests",
                windowTitle: "Data Toolkit Diagnostics Tests",
                menuPath: "Window/Data Toolkit Diagnostics Tests",
                editorPrefsPrefix: "ZGS_DataToolkitDiagnosticsTests",
                searchRoots: new[] { TestRoot },
                excludedPaths: Array.Empty<string>(),
                defaultInspectorMode: inspectorMode);
        }

        private static void CreateTestAsset(string path)
        {
            var asset = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssetIfDirty(asset);
        }

        private static void CreateSubAsset(string path)
        {
            var host = ScriptableObject.CreateInstance<ToolkitHostTestData>();
            AssetDatabase.CreateAsset(host, path);
            var child = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            child.name = "SelectedSubAsset";
            AssetDatabase.AddObjectToAsset(child, path);
            AssetDatabase.SaveAssetIfDirty(host);
            AssetDatabase.ImportAsset(path);
        }

        private sealed class SelectedDataInspectorProvider : IDataToolkitAssetInspectorProvider
        {
            public int Order => 0;

            public bool CanInspect(DataToolkitContext context, UnityEngine.Object asset)
            {
                return asset is SelectedToolkitTestData;
            }

            public IAssetInspector CreateInspector(DataToolkitContext context)
            {
                return new NullAssetInspector();
            }
        }

        private sealed class NullAssetInspector : IAssetInspector
        {
            public bool CanInspect(UnityEngine.Object asset)
            {
                return asset != null;
            }

            public void SetTarget(UnityEngine.Object asset)
            {
            }

            public void Draw()
            {
            }

            public void Dispose()
            {
            }
        }
    }
}
