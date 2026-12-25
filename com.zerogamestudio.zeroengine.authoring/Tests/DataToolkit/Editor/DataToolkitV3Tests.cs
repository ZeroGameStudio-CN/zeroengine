using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using ZeroEngine.EditorUI;
using ZeroEngine.EditorUI.Toolkit;
using Object = UnityEngine.Object;

namespace ZGS.DataToolkit.Editor.Tests
{
    [TestFixture]
    public sealed class DataToolkitV3Tests
    {
        private static readonly string[] EditorPrefSuffixes =
        {
            "SelectedType", "SelectedAssetGuid", "SelectedAssetPath",
            "TypeSearch", "AssetSearch",
            "TypeColumnWidth", "AssetColumnWidth",
            "TypeScrollX", "TypeScrollY",
            "AssetScrollX", "AssetScrollY",
            "InspectorScrollX", "InspectorScrollY",
            "BodyScrollX"
        };

        private string testRoot;
        private string testFolderName;
        private string outsideRoot;
        private string outsideFolderName;
        private string tempDir;
        private string statePath;
        private Object previousSelection;
        private IDataToolkitFavoritesService previousFavoritesService;
        private DataToolkitUserStateStore previousStateStore;
        private (string ModuleId, string PanelId)[] previousWorkspaceRoutes;
        private readonly List<string> createdPrefPrefixes = new();

        [SetUp]
        public void SetUp()
        {
            previousSelection = Selection.activeObject;
            previousFavoritesService = DataToolkitFavoritesRegistry.Current;
            previousStateStore = DataToolkitUserStateStore.TestOverride;
            previousWorkspaceRoutes = DataToolkitNavigation.SnapshotWorkspaceRoutesForTests();
            createdPrefPrefixes.Clear();

            string suffix = Guid.NewGuid().ToString("N").Substring(0, 12);
            testFolderName = "__ZGSDataToolkitV3Tests_" + suffix;
            testRoot = "Assets/" + testFolderName;
            outsideFolderName = "__ZGSDataToolkitV3Outside_" + suffix;
            outsideRoot = "Assets/" + outsideFolderName;

            AssetDatabase.CreateFolder("Assets", testFolderName);
            AssetDatabase.CreateFolder("Assets", outsideFolderName);

            tempDir = Path.Combine(Path.GetTempPath(), "ZeDataToolkitV3_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            statePath = Path.Combine(tempDir, "ZeroEngine.DataToolkit.v1.json");
            DataToolkitUserStateStore.TestOverride = new DataToolkitUserStateStore(statePath);
            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
        }

        [TearDown]
        public void TearDown()
        {
            DataToolkitUserStateStore.TestOverride = previousStateStore;
            DataToolkitNavigation.RestoreWorkspaceRoutesForTests(previousWorkspaceRoutes);
            // Always restore the original registered Favorites service (never leave domain stripped).
            if (!ReferenceEquals(DataToolkitFavoritesRegistry.Current, previousFavoritesService))
                DataToolkitFavoritesRegistry.Register(previousFavoritesService);

            Selection.activeObject = previousSelection;

            for (int i = 0; i < createdPrefPrefixes.Count; i++)
            {
                string prefix = createdPrefPrefixes[i];
                for (int s = 0; s < EditorPrefSuffixes.Length; s++)
                    EditorPrefs.DeleteKey(prefix + "_" + EditorPrefSuffixes[s]);
            }
            createdPrefPrefixes.Clear();

            if (!string.IsNullOrEmpty(testRoot) && AssetDatabase.IsValidFolder(testRoot))
                AssetDatabase.DeleteAsset(testRoot);
            if (!string.IsNullOrEmpty(outsideRoot) && AssetDatabase.IsValidFolder(outsideRoot))
                AssetDatabase.DeleteAsset(outsideRoot);

            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, true);

            ManageableDataTypeDiscovery.ClearCache();
            AssetDiscoveryService.ClearCaches();
            LogAssert.ignoreFailingMessages = false;
        }

        [Test]
        public void NavigationRoute_RoundTripsVersionedDt1AndLegacyTypeRoutes()
        {
            string typeId = typeof(SelectedToolkitTestData).AssemblyQualifiedName;
            string route = DataToolkitNavigation.FormatAssetRoute("0123456789abcdef0123456789abcdef", typeof(SelectedToolkitTestData));
            Assert.That(route, Does.StartWith("dt1/0123456789abcdef0123456789abcdef/"));

            Assert.That(DataToolkitNavigation.TryParseRoute(route, out var parsed), Is.True);
            Assert.That(parsed.IsVersionedRoute, Is.True);
            Assert.That(parsed.AssetGuid, Is.EqualTo("0123456789abcdef0123456789abcdef"));
            Assert.That(parsed.TypeId, Is.EqualTo(typeId));

            Assert.That(DataToolkitNavigation.TryParseRoute(typeId, out var legacy), Is.True);
            Assert.That(legacy.IsVersionedRoute, Is.False);
            Assert.That(legacy.AssetGuid, Is.Empty);
            Assert.That(legacy.TypeId, Is.EqualTo(typeId));

            Assert.That(DataToolkitNavigation.TryParseRoute("   ", out _), Is.False);
        }

        [Test]
        public void AssetIndex_IndexesAndRanksGlobalSearchWithFavoritesAndRecentBoost()
        {
            string aPath = CreateAsset("AlphaSword");
            string bPath = CreateAsset("BetaSpear");
            string bGuid = AssetDatabase.AssetPathToGUID(bPath);
            string aGuid = AssetDatabase.AssetPathToGUID(aPath);

            var settings = CreateSettings("IndexSearch");
            using var index = new DataToolkitAssetIndex(settings);
            index.EnsureAllTypesIndexedSync();

            var assets = index.GetAssetsForType(typeof(SelectedToolkitTestData));
            Assert.That(assets.Select(a => a.FileName), Is.EquivalentTo(new[] { "AlphaSword", "BetaSpear" }));
            Assert.That(index.FindAssetByGuid(bGuid)?.AssetPath, Is.EqualTo(bPath));

            var favSearch = index.SearchGlobal("a", new[] { bGuid }, new[] { bGuid });
            Assert.That(favSearch.Any(r => r.Kind == DataToolkitGlobalSearchKind.Asset && r.AssetEntry.Guid == bGuid && r.IsFavorited && r.IsRecent), Is.True);
            Assert.That(favSearch.Any(r => r.Kind == DataToolkitGlobalSearchKind.Asset && r.AssetEntry.Guid == aGuid), Is.True);

            var exactSearch = index.SearchGlobal("BetaSpear", null, null);
            Assert.That(exactSearch.First().AssetEntry?.FileName, Is.EqualTo("BetaSpear"));
        }

        [Test]
        public void AssetIndex_IncrementalInvalidationHandlesSubAssetsAndNonDotAssetExtensions()
        {
            // 1. Sub-asset added to and removed from a manageable host container.
            string hostPath = $"{testRoot}/ManageableHost.asset";
            var host = ScriptableObject.CreateInstance<ManageableHostToolkitTestData>();
            host.name = "ManageableHost";
            AssetDatabase.CreateAsset(host, hostPath);
            AssetDatabase.SaveAssetIfDirty(host);
            AssetDatabase.ImportAsset(hostPath, ImportAssetOptions.ForceSynchronousImport);

            var settings = CreateSettings("SubAssetInvalidation");
            using var index = new DataToolkitAssetIndex(settings);
            index.EnsureAllTypesIndexedSync();

            Assert.That(index.GetAssetsForType(typeof(ManageableHostToolkitTestData)).Any(e => e.AssetPath == hostPath), Is.True);
            Assert.That(index.GetAssetsForType(typeof(SelectedToolkitTestData)).Any(e => e.AssetPath == hostPath), Is.False);

            // Add manageable sub-asset to manageable host and notify incremental change.
            var sub = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            sub.name = "NestedSubData";
            AssetDatabase.AddObjectToAsset(sub, host);
            EditorUtility.SetDirty(host);
            AssetDatabase.SaveAssetIfDirty(host);
            AssetDatabase.ImportAsset(hostPath, ImportAssetOptions.ForceSynchronousImport);
            index.NotifyAssetChangesForTests(new[] { hostPath }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

            Assert.That(index.GetAssetsForType(typeof(SelectedToolkitTestData)).Any(e => e.AssetPath == hostPath), Is.True,
                "Adding a manageable sub-asset into a manageable host must invalidate the sub-asset type.");

            // Remove sub-asset from host and notify incremental change.
            Object.DestroyImmediate(sub, allowDestroyingAssets: true);
            EditorUtility.SetDirty(host);
            AssetDatabase.SaveAssetIfDirty(host);
            AssetDatabase.ImportAsset(hostPath, ImportAssetOptions.ForceSynchronousImport);
            index.NotifyAssetChangesForTests(new[] { hostPath }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

            Assert.That(index.GetAssetsForType(typeof(SelectedToolkitTestData)).Any(e => e.AssetPath == hostPath), Is.False,
                "Removing a manageable sub-asset from a manageable host must invalidate prior owner type via reverse map.");

            // 2. Non-.asset extensions (e.g. .playable, .inputactions, .guiskin) pass path filtering while code/textures/prefabs are skipped.
            Assert.That(DataToolkitAssetIndex.IsPotentialScriptableObjectPath($"{testRoot}/Cutscene.playable"), Is.True);
            Assert.That(DataToolkitAssetIndex.IsPotentialScriptableObjectPath($"{testRoot}/Controls.inputactions"), Is.True);
            Assert.That(DataToolkitAssetIndex.IsPotentialScriptableObjectPath($"{testRoot}/Custom.asset"), Is.True);
            Assert.That(DataToolkitAssetIndex.IsPotentialScriptableObjectPath($"{testRoot}/Script.cs"), Is.False);
            Assert.That(DataToolkitAssetIndex.IsPotentialScriptableObjectPath($"{testRoot}/Icon.png"), Is.False);
            Assert.That(DataToolkitAssetIndex.IsPotentialScriptableObjectPath($"{testRoot}/Unit.prefab"), Is.False);

            string playablePath = $"{testRoot}/CustomExt.playable";
            var playableObj = ScriptableObject.CreateInstance<TestManageablePlayableAsset>();
            AssetDatabase.CreateAsset(playableObj, playablePath);
            AssetDatabase.SaveAssetIfDirty(playableObj);
            index.NotifyAssetChangesForTests(new[] { playablePath }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
            Assert.That(index.GetAssetsForType(typeof(TestManageablePlayableAsset)).Any(e => e.AssetPath == playablePath), Is.True);

            string movedPlayablePath = $"{testRoot}/CustomExtMoved.playable";
            Assert.That(AssetDatabase.MoveAsset(playablePath, movedPlayablePath), Is.Empty);
            index.NotifyAssetChangesForTests(Array.Empty<string>(), Array.Empty<string>(), new[] { movedPlayablePath }, new[] { playablePath });
            Assert.That(index.GetAssetsForType(typeof(TestManageablePlayableAsset)).Any(e => e.AssetPath == movedPlayablePath), Is.True);
            Assert.That(index.GetAssetsForType(typeof(TestManageablePlayableAsset)).Any(e => e.AssetPath == playablePath), Is.False);

            AssetDatabase.DeleteAsset(movedPlayablePath);
            index.NotifyAssetChangesForTests(Array.Empty<string>(), new[] { movedPlayablePath }, Array.Empty<string>(), Array.Empty<string>());
            Assert.That(index.GetAssetsForType(typeof(TestManageablePlayableAsset)).Any(e => e.AssetPath == movedPlayablePath), Is.False);
        }

        [Test]
        public void UserStateStore_IsolatesScopes_MergesConcurrentStores_AndPreservesCorruptOrFutureSchema()
        {
            var settings = CreateSettings("MigrateTest");
            EditorPrefs.SetString(settings.PrefKey("TypeSearch"), "Weapon");
            EditorPrefs.SetFloat(settings.PrefKey("TypeColumnWidth"), 240f);

            var storeA = new DataToolkitUserStateStore(statePath);
            var storeB = new DataToolkitUserStateStore(statePath);

            var standalone = storeA.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            var embedded = storeB.LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            Assert.That(standalone.typeSearch, Is.EqualTo("Weapon"));
            Assert.That(standalone.typeColumnWidth, Is.EqualTo(240f).Within(0.01f));
            Assert.That(standalone.legacyMigrated, Is.True);

            // Store A saves Standalone, then stale Store B saves Embedded -> BOTH scopes must survive merge!
            standalone.leftRailCollapsed = true;
            standalone.density = (int)DataToolkitListDensity.Cozy;
            DataToolkitUserStateStore.PushRecentGuid(standalone.recentAssetGuids, "guid-1");
            DataToolkitUserStateStore.PushRecentGuid(standalone.recentAssetGuids, "guid-2");
            DataToolkitUserStateStore.PushRecentGuid(standalone.recentAssetGuids, "guid-1");
            storeA.Save(settings, DataToolkitHostKind.Standalone, standalone);

            embedded.diagnosticsDrawerOpen = true;
            embedded.density = (int)DataToolkitListDensity.Compact;
            storeB.Save(settings, DataToolkitHostKind.Embedded, embedded);

            Assert.That(File.Exists(statePath + ".bak"), Is.True, "Atomic replace must preserve a .bak backup.");
            Assert.That(Directory.GetFiles(tempDir, "*.tmp"), Is.Empty, "No temp files may linger after save.");

            var reloadedStandalone = new DataToolkitUserStateStore(statePath).LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            var reloadedEmbedded = new DataToolkitUserStateStore(statePath).LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            Assert.That(reloadedStandalone.leftRailCollapsed, Is.True);
            Assert.That(reloadedStandalone.density, Is.EqualTo((int)DataToolkitListDensity.Cozy));
            Assert.That(reloadedStandalone.recentAssetGuids, Is.EqualTo(new[] { "guid-1", "guid-2" }));
            Assert.That(reloadedEmbedded.diagnosticsDrawerOpen, Is.True);
            Assert.That(reloadedEmbedded.leftRailCollapsed, Is.False);

            // Corrupt JSON must be preserved byte-for-byte without overwrite.
            string corruptPath = Path.Combine(tempDir, "corrupt.json");
            byte[] corruptBytes = System.Text.Encoding.UTF8.GetBytes("{corrupt json!!!");
            File.WriteAllBytes(corruptPath, corruptBytes);
            var corruptStore = new DataToolkitUserStateStore(corruptPath);
            var corruptState = corruptStore.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            Assert.That(corruptStore.IsReadOnlyDueToLoadError, Is.True);
            corruptState.leftRailCollapsed = true;
            corruptStore.Save(settings, DataToolkitHostKind.Standalone, corruptState);
            Assert.That(File.ReadAllBytes(corruptPath), Is.EqualTo(corruptBytes));

            // Future schemaVersion > 1 must be preserved byte-for-byte without overwrite.
            string futurePath = Path.Combine(tempDir, "future.json");
            byte[] futureBytes = System.Text.Encoding.UTF8.GetBytes("{\"schemaVersion\":99,\"scopes\":[]}");
            File.WriteAllBytes(futurePath, futureBytes);
            var futureStore = new DataToolkitUserStateStore(futurePath);
            var futureState = futureStore.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            Assert.That(futureStore.IsReadOnlyDueToLoadError, Is.True);
            futureState.leftRailCollapsed = true;
            futureStore.Save(settings, DataToolkitHostKind.Standalone, futureState);
            Assert.That(File.ReadAllBytes(futurePath), Is.EqualTo(futureBytes));
        }

        [Test]
        public void Session_RoutesColdStartDt1_TracksHistory_DeduplicatesCommandsAndRestoresRegistry()
        {
            string pathA = CreateAsset("ItemA");
            string pathB = CreateAsset("ItemB");
            string guidA = AssetDatabase.AssetPathToGUID(pathA);
            string guidB = AssetDatabase.AssetPathToGUID(pathB);

            var dualProvider = new DualCommandAndLegacyHeaderProvider();
            var legacyOnly = new LegacyOnlyHeaderProvider();
            var throwingCmd = new ThrowingCommandProvider();
            var settings = CreateSettings("SessionTest");
            var profile = new DataToolkitProjectProfile(
                settings,
                toolbarProviders: null,
                assetInspectorProviders: null,
                headerActionProviders: new IDataToolkitHeaderActionProvider[] { dualProvider, legacyOnly },
                commandProviders: new IDataToolkitCommandProvider[] { throwingCmd });

            var beforeRegistry = DataToolkitFavoritesRegistry.Current;
            var fakeFav = new FakeFavoritesService();
            DataToolkitFavoritesRegistry.Register(fakeFav);
            try
            {
                using var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Embedded, new DataToolkitUserStateStore(statePath));

                // Deduplication: dualProvider exposed as command, excluded from legacy IMGUI strip!
                LogAssert.Expect(LogType.Exception, new Regex("Simulated command error"));
                var commands = session.GetVisibleCommands();
                Assert.That(commands.Select(c => c.Id), Is.EqualTo(new[] { "dual.load-all" }));
                var legacyHeaders = session.GetLegacyHeaderActionProviders(excludeCommandProviders: true);
                Assert.That(legacyHeaders, Is.EqualTo(new IDataToolkitHeaderActionProvider[] { legacyOnly }));

                // Second call does NOT re-log disabled throwing command provider.
                Assert.That(session.GetVisibleCommands().Select(c => c.Id), Is.EqualTo(new[] { "dual.load-all" }));

                // Versioned dt1 route returns Resolved and selects exact type & asset by GUID.
                string routeB = DataToolkitNavigation.FormatAssetRoute(guidB, typeof(SelectedToolkitTestData));
                Assert.That(session.TryApplyRouteWithStatus(routeB), Is.EqualTo(DataToolkitNavigationStatus.Resolved));
                Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidB));
                Assert.That(session.SelectedAssetPath, Is.EqualTo(pathB));

                // Navigate to A -> Back returns to B -> Forward returns to A.
                Assert.That(session.SelectAssetByPath(pathA), Is.True);
                Assert.That(session.CanGoBack, Is.True);
                Assert.That(session.GoBack(), Is.True);
                Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidB));
                Assert.That(session.CanGoForward, Is.True);
                Assert.That(session.GoForward(), Is.True);
                Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidA));

                // Bidirectional Favorites sync.
                int favEvents = 0;
                session.FavoritesChanged += () => favEvents++;
                Assert.That(session.ToggleFavoriteSelectedAsset(), Is.True);
                Assert.That(session.IsAssetFavorited(guidA), Is.True);
                Assert.That(session.GetFavoritedInScopeCount(), Is.EqualTo(1));
                Assert.That(favEvents, Is.GreaterThanOrEqualTo(1));
            }
            finally
            {
                DataToolkitFavoritesRegistry.Register(beforeRegistry);
            }

            Assert.That(DataToolkitFavoritesRegistry.Current, Is.SameAs(beforeRegistry),
                "Test cleanup must restore the exact pre-existing Favorites service instance.");
        }

        [Test]
        public void Session_TracksGuidAcrossMoveDeletePathReuse_AndRejectsOutOfScopeOrCancelledRoutes()
        {
            string pathA = CreateAsset("MoveTargetA");
            string guidA = AssetDatabase.AssetPathToGUID(pathA);
            string outsidePath = CreateAssetInFolder(outsideRoot, "OutOfScopeAsset");
            string outsideGuid = AssetDatabase.AssetPathToGUID(outsidePath);

            var settings = CreateSettings("MoveAndRouteTest");
            var profile = new DataToolkitProjectProfile(settings);
            using var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Standalone, new DataToolkitUserStateStore(statePath));

            Assert.That(session.SelectAssetByPath(pathA), Is.True);
            Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidA));

            // 1. Out-of-scope dt1 route must return Failed immediately without mutating active selection or queuing pending route.
            string outRoute = DataToolkitNavigation.FormatAssetRoute(outsideGuid, typeof(SelectedToolkitTestData));
            Assert.That(session.TryApplyRouteWithStatus(outRoute), Is.EqualTo(DataToolkitNavigationStatus.Failed));
            Assert.That(session.HasPendingRoute, Is.False);
            Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidA));

            // 2. Unimported GUID returns Accepted (not Resolved), keeps A selected, and user navigation cancels it!
            string pendingRoute = DataToolkitNavigation.FormatAssetRoute("ffffffffffffffffffffffffffffffff", typeof(SelectedToolkitTestData));
            Assert.That(session.TryApplyRouteWithStatus(pendingRoute), Is.EqualTo(DataToolkitNavigationStatus.Accepted));
            Assert.That(session.HasPendingRoute, Is.True);
            Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidA));
            session.SelectType(typeof(ToolkitAttributedTestData));
            Assert.That(session.HasPendingRoute, Is.False, "Manual user navigation must cancel pending cold-start routes.");

            // Reselect A to test move + path reuse.
            session.SelectType(typeof(SelectedToolkitTestData));
            Assert.That(session.SelectAssetByPath(pathA), Is.True);

            // 3. Move A -> A2 and create new B at A's old path -> selection must follow guidA to A2, never hijack to B!
            string pathA2 = $"{testRoot}/MoveTargetA2.asset";
            Assert.That(AssetDatabase.MoveAsset(pathA, pathA2), Is.Empty);
            string pathB = CreateAsset("MoveTargetA"); // reuses old pathA!
            string guidB = AssetDatabase.AssetPathToGUID(pathB);
            Assert.That(guidB, Is.Not.EqualTo(guidA));

            session.Index.NotifyAssetChangesForTests(
                new[] { pathB },
                Array.Empty<string>(),
                new[] { pathA2 },
                new[] { pathA });

            Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidA));
            Assert.That(session.SelectedAssetPath, Is.EqualTo(pathA2));
            Assert.That(EditorPrefs.GetString(settings.PrefKey("SelectedAssetGuid")), Is.EqualTo(guidA));

            // 4. Delete A2 -> selection clears cleanly instead of reviving B at old path.
            AssetDatabase.DeleteAsset(pathA2);
            session.Index.NotifyAssetChangesForTests(Array.Empty<string>(), new[] { pathA2 }, Array.Empty<string>(), Array.Empty<string>());
            Assert.That(session.SelectedAsset, Is.Null);
            Assert.That(session.SelectedAssetGuid, Is.Empty);
            Assert.That(session.SelectedAssetPath, Is.Empty);
        }

        [Test]
        public void InspectorHost_FailedTargetCreationNeverDrawsStaleAsset_BalancesChangeCheck_AndDirtiesDrawnAsset()
        {
            string pathA = CreateAsset("InspectorA");
            string pathB = CreateAsset("InspectorB");
            string pathC = CreateAsset("InspectorC");
            var assetA = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(pathA);
            var assetB = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(pathB);
            var assetC = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(pathC);
            var settings = CreateSettings("InspectorTransactionalTest");
            var context = new DataToolkitContext(settings);

            var inspectorA = new CountingTestInspector();
            var inspectorC = new CountingTestInspector();
            var throwingCreateProvider = new ConditionalTestInspectorProvider(
                asset => ReferenceEquals(asset, assetB),
                _ => throw new InvalidOperationException("Simulated CreateInspector failure"));
            var providerA = new ConditionalTestInspectorProvider(
                asset => ReferenceEquals(asset, assetA),
                _ => inspectorA);
            var providerC = new ConditionalTestInspectorProvider(
                asset => ReferenceEquals(asset, assetC),
                _ => inspectorC);

            using var host = new DataToolkitInspectorHost();
            host.Configure(context, new IDataToolkitAssetInspectorProvider[] { throwingCreateProvider, providerA, providerC });

            // 1. Mount A and draw once.
            host.SetTarget(assetA, pathA, allowFullInspectorOverride: false);
            Assert.That(host.IsActiveInspectorReady, Is.True);
            host.DrawActiveInspectorProtected();
            Assert.That(inspectorA.DrawCount, Is.EqualTo(1));

            // 2. Switch to B whose CreateInspector throws -> error state shown, A MUST NEVER draw again!
            LogAssert.Expect(LogType.Exception, new Regex("Simulated CreateInspector failure"));
            host.SetTarget(assetB, pathB, allowFullInspectorOverride: false);
            Assert.That(host.IsActiveInspectorReady, Is.False);
            Assert.That(host.HasActiveError, Is.True);
            host.DrawActiveInspectorProtected();
            Assert.That(inspectorA.DrawCount, Is.EqualTo(1), "Stale inspector A must never draw after switching to failed target B.");

            // 3. Recover cleanly by switching to C.
            host.SetTarget(assetC, pathC, allowFullInspectorOverride: false);
            Assert.That(host.IsActiveInspectorReady, Is.True);
            Assert.That(host.HasActiveError, Is.False);
            host.DrawActiveInspectorProtected();
            Assert.That(inspectorC.DrawCount, Is.EqualTo(1));

            // 4. Exception during Draw balances BeginChangeCheck/EndChangeCheck cleanly
            //    even when an outer change-check scope is already dirty (proves EndChangeCheck did not eat outer scope).
            var throwingDrawProvider = new ConditionalTestInspectorProvider(
                asset => ReferenceEquals(asset, assetA),
                _ => new ThrowingDrawInspector());
            host.Configure(context, new IDataToolkitAssetInspectorProvider[] { throwingDrawProvider });
            LogAssert.Expect(LogType.Exception, new Regex("Simulated draw exception"));
            host.SetTarget(assetA, pathA, allowFullInspectorOverride: false);

            EditorGUI.BeginChangeCheck();
            GUI.changed = true;
            host.DrawActiveInspectorProtected();
            bool outerChangedWhenDirty = EditorGUI.EndChangeCheck();
            Assert.That(outerChangedWhenDirty, Is.True, "Balanced inner EndChangeCheck must preserve outer GUI.changed=true.");

            EditorGUI.BeginChangeCheck();
            host.DrawActiveInspectorProtected();
            bool outerChangedWhenClean = EditorGUI.EndChangeCheck();
            Assert.That(outerChangedWhenClean, Is.False, "Balanced inner EndChangeCheck must leave clean outer scope false.");

            // 5. Mid-draw SetTarget(C) defers swap until after Draw completes and marks A (not C) dirty.
            EditorUtility.ClearDirty(assetA);
            EditorUtility.ClearDirty(assetC);
            var midDrawSwapInspector = new MidDrawSwapInspector(() =>
            {
                GUI.changed = true;
                host.SetTarget(assetC, pathC, allowFullInspectorOverride: false);
            });
            host.Configure(context, new IDataToolkitAssetInspectorProvider[]
            {
                new ConditionalTestInspectorProvider(asset => ReferenceEquals(asset, assetA), _ => midDrawSwapInspector),
                providerC
            });
            host.SetTarget(assetA, pathA, allowFullInspectorOverride: false);
            host.DrawActiveInspectorProtected();

            Assert.That(EditorUtility.IsDirty(assetA), Is.True, "Asset A was actually edited during Draw and must be marked dirty.");
            Assert.That(EditorUtility.IsDirty(assetC), Is.False, "Deferred target C must not be marked dirty by A's edit.");
            Assert.That(host.ActiveTargetAsset, Is.SameAs(assetC), "Deferred target C commits cleanly once Draw finishes.");

            // 6. Re-entrant SetTarget(C) during CreateInspector(B) discards B's inspector and binds/dirties C only!
            EditorUtility.ClearDirty(assetB);
            EditorUtility.ClearDirty(assetC);
            var inspectorB = new CountingTestInspector();
            var dirtyingC = new MidDrawSwapInspector(() => GUI.changed = true);
            var reentrantCreateBProvider = new ConditionalTestInspectorProvider(
                asset => ReferenceEquals(asset, assetB),
                _ =>
                {
                    host.SetTarget(assetC, pathC, allowFullInspectorOverride: false);
                    return inspectorB;
                });
            host.Configure(context, new IDataToolkitAssetInspectorProvider[]
            {
                reentrantCreateBProvider,
                new ConditionalTestInspectorProvider(asset => ReferenceEquals(asset, assetC), _ => dirtyingC)
            });
            host.SetTarget(assetB, pathB, allowFullInspectorOverride: false);
            Assert.That(host.ActiveTargetAsset, Is.SameAs(assetC));
            Assert.That(host.IsActiveInspectorReady, Is.True);
            host.DrawActiveInspectorProtected();
            Assert.That(inspectorB.DrawCount, Is.Zero, "Superseded B inspector created before redirect must never draw.");
            Assert.That(EditorUtility.IsDirty(assetC), Is.True);
            Assert.That(EditorUtility.IsDirty(assetB), Is.False);
        }

        [Test]
        public void InspectorHost_ProvidersAndGuiUtility_PropagateDirectAndWrappedExitGuiExceptions()
        {
            string path = CreateAsset("ExitGuiTarget");
            var asset = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(path);
            var settings = CreateSettings("ExitGuiTest");
            var context = new DataToolkitContext(settings);

            var directProvider = new ExitGuiInspectorProvider(wrapInTargetInvocation: false);
            using var host1 = new DataToolkitInspectorHost();
            host1.Configure(context, new IDataToolkitAssetInspectorProvider[] { directProvider });
            host1.SetTarget(asset, path, allowFullInspectorOverride: false);
            Assert.Throws<ExitGUIException>(() => host1.DrawActiveInspectorProtected());

            var wrappedProvider = new ExitGuiInspectorProvider(wrapInTargetInvocation: true);
            using var host2 = new DataToolkitInspectorHost();
            host2.Configure(context, new IDataToolkitAssetInspectorProvider[] { wrappedProvider });
            host2.SetTarget(asset, path, allowFullInspectorOverride: false);
            Assert.Throws<ExitGUIException>(() => host2.DrawActiveInspectorProtected());

            // Shared guard handles multi-level wrapped ExitGUIException too.
            var deepWrapped = new TargetInvocationException(new InvalidOperationException("outer", new ExitGUIException()));
            Assert.Throws<ExitGUIException>(() => DataToolkitGuiUtility.RethrowIfExitGui(deepWrapped));

            // F14: Wrapped ExitGUIException in IsVisible, GetCommands, and CanInspect must propagate without disabling provider!
            var exitToolbar = new ExitGuiToolbarProvider();
            var exitCommand = new ExitGuiCommandProvider();
            var exitCanInspect = new ExitGuiCanInspectProvider();
            var profile = new DataToolkitProjectProfile(
                settings,
                toolbarProviders: new IDataToolkitToolbarProvider[] { exitToolbar },
                assetInspectorProviders: new IDataToolkitAssetInspectorProvider[] { exitCanInspect },
                headerActionProviders: null,
                commandProviders: new IDataToolkitCommandProvider[] { exitCommand });
            using var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Standalone, new DataToolkitUserStateStore(statePath));

            Assert.Throws<ExitGUIException>(() => session.GetLegacyToolbarProviders(excludeCommandProviders: false));
            Assert.That(session.DisabledToolbarProviders.Contains(exitToolbar), Is.False,
                "Wrapped ExitGUIException in IsVisible must NOT disable the toolbar provider.");

            Assert.Throws<ExitGUIException>(() => session.GetVisibleCommands());

            Assert.Throws<ExitGUIException>(() =>
                DataToolkitInspectorResolver.FindCustomProvider(context, new IDataToolkitAssetInspectorProvider[] { exitCanInspect }, asset));
        }

        [Test]
        public void UserStateStore_BackupRecovery_StaleStoreReadAndMutexTimeoutPreserveState()
        {
            var settings = CreateSettings("RecoveryStoreTest");

            // 1. F06: Primary missing, only .bak exists with BOTH Standalone and Embedded scopes ->
            //    loading and saving Standalone TWICE must preserve Embedded scope!
            string bakOnlyPath = Path.Combine(tempDir, "bak_only.json");
            var seedStore = new DataToolkitUserStateStore(bakOnlyPath);
            var s1 = seedStore.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            s1.leftRailCollapsed = true;
            seedStore.Save(settings, DataToolkitHostKind.Standalone, s1);
            var e1 = seedStore.LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            e1.diagnosticsDrawerOpen = true;
            e1.density = (int)DataToolkitListDensity.Cozy;
            seedStore.Save(settings, DataToolkitHostKind.Embedded, e1);
            // Force a second save so .bak contains BOTH scopes, then remove primary file!
            File.Copy(bakOnlyPath, bakOnlyPath + ".bak", overwrite: true);
            File.Delete(bakOnlyPath);

            var recoveryStore = new DataToolkitUserStateStore(bakOnlyPath);
            var recoveredStandalone = recoveryStore.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            Assert.That(recoveredStandalone.leftRailCollapsed, Is.True);
            recoveredStandalone.typeSearch = "Updated1";
            recoveryStore.Save(settings, DataToolkitHostKind.Standalone, recoveredStandalone);
            recoveredStandalone.typeSearch = "Updated2";
            recoveryStore.Save(settings, DataToolkitHostKind.Standalone, recoveredStandalone);

            var checkEmbedded = new DataToolkitUserStateStore(bakOnlyPath).LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            Assert.That(checkEmbedded.diagnosticsDrawerOpen, Is.True, "Backup recovery save must preserve sibling Embedded scope.");
            Assert.That(checkEmbedded.density, Is.EqualTo((int)DataToolkitListDensity.Cozy));

            // 2. F07: Stale Store A loads Standalone, Store B saves Embedded -> A reading Embedded must NOT overwrite B!
            string stalePath = Path.Combine(tempDir, "stale_store.json");
            var staleStoreA = new DataToolkitUserStateStore(stalePath);
            var staleStoreB = new DataToolkitUserStateStore(stalePath);
            staleStoreA.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            var bEmb = staleStoreB.LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            bEmb.leftRailCollapsed = true;
            DataToolkitUserStateStore.PushRecentGuid(bEmb.recentAssetGuids, "recent-from-b");
            staleStoreB.Save(settings, DataToolkitHostKind.Embedded, bEmb);

            var aEmb = staleStoreA.LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            Assert.That(aEmb.leftRailCollapsed, Is.True, "Stale Store A must read latest Embedded scope from disk instead of overwriting it.");
            Assert.That(aEmb.recentAssetGuids, Contains.Item("recent-from-b"));
            var verifyDisk = new DataToolkitUserStateStore(stalePath).LoadOrMigrate(settings, DataToolkitHostKind.Embedded);
            Assert.That(verifyDisk.leftRailCollapsed, Is.True);

            // 3. F08: Held named Mutex causes Save to time out and abort write cleanly without modifying bytes.
            string lockPath = Path.Combine(tempDir, "locked_store.json");
            var lockStore = new DataToolkitUserStateStore(lockPath) { LockTimeoutOverrideForTests = TimeSpan.FromMilliseconds(60) };
            var initial = lockStore.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            initial.typeSearch = "BeforeLock";
            lockStore.Save(settings, DataToolkitHostKind.Standalone, initial);
            byte[] beforeBytes = File.ReadAllBytes(lockPath);

            using var acquiredEvent = new ManualResetEventSlim(false);
            using var releaseEvent = new ManualResetEventSlim(false);
            var holderTask = Task.Run(() =>
            {
                using var holder = new Mutex(false, lockStore.MutexNameForTests);
                if (holder.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    try
                    {
                        acquiredEvent.Set();
                        releaseEvent.Wait(TimeSpan.FromSeconds(5));
                    }
                    finally
                    {
                        holder.ReleaseMutex();
                    }
                }
            });

            Assert.That(acquiredEvent.Wait(TimeSpan.FromSeconds(5)), Is.True);
            try
            {
                initial.typeSearch = "ShouldNotWriteWhileLocked";
                LogAssert.Expect(LogType.Warning, new Regex("Timed out waiting for lock"));
                lockStore.Save(settings, DataToolkitHostKind.Standalone, initial);
                Assert.That(lockStore.LastSaveSkippedDueToLockTimeout, Is.True);
                Assert.That(File.ReadAllBytes(lockPath), Is.EqualTo(beforeBytes));
            }
            finally
            {
                releaseEvent.Set();
                holderTask.Wait(TimeSpan.FromSeconds(5));
            }

            lockStore.Save(settings, DataToolkitHostKind.Standalone, initial);
            Assert.That(lockStore.LastSaveSkippedDueToLockTimeout, Is.False);
            Assert.That(new DataToolkitUserStateStore(lockPath).LoadOrMigrate(settings, DataToolkitHostKind.Standalone).typeSearch,
                Is.EqualTo("ShouldNotWriteWhileLocked"));
        }

        [Test]
        public void SessionAndIndex_EnforceMainGuidPriority_StaleEntries_MismatchedRoutes_AndHistoryConsistency()
        {
            // F09: Same file has manageable main asset Host + manageable sub-asset Child ->
            // ResolveEntriesForGuids MUST always return Host regardless of warmup order!
            string pairPath = $"{testRoot}/HostAndSubPair.asset";
            var hostObj = ScriptableObject.CreateInstance<ManageableHostToolkitTestData>();
            hostObj.name = "HostMain";
            AssetDatabase.CreateAsset(hostObj, pairPath);
            var childObj = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            childObj.name = "ChildSub";
            AssetDatabase.AddObjectToAsset(childObj, hostObj);
            EditorUtility.SetDirty(hostObj);
            AssetDatabase.SaveAssetIfDirty(hostObj);
            AssetDatabase.ImportAsset(pairPath, ImportAssetOptions.ForceSynchronousImport);
            string pairGuid = AssetDatabase.AssetPathToGUID(pairPath);

            var settings = CreateSettings("MainAndHistoryTest");
            using (var idx1 = new DataToolkitAssetIndex(settings))
            {
                // Order 1: Host then Child
                _ = idx1.GetAssetsForType(typeof(ManageableHostToolkitTestData));
                _ = idx1.GetAssetsForType(typeof(SelectedToolkitTestData));
                var resolved1 = idx1.ResolveEntriesForGuids(new[] { pairGuid });
                Assert.That(resolved1.Single().AssetType, Is.EqualTo(typeof(ManageableHostToolkitTestData)));
            }
            using (var idx2 = new DataToolkitAssetIndex(settings))
            {
                // Order 2: Child then Host
                _ = idx2.GetAssetsForType(typeof(SelectedToolkitTestData));
                _ = idx2.GetAssetsForType(typeof(ManageableHostToolkitTestData));
                var resolved2 = idx2.ResolveEntriesForGuids(new[] { pairGuid });
                Assert.That(resolved2.Single().AssetType, Is.EqualTo(typeof(ManageableHostToolkitTestData)));
            }

            // F03 + F04: Stale list entry, mismatched dt1 route, and deleted history GoBack consistency.
            string pathA = CreateAsset("EntryA");
            string pathB = CreateAsset("EntryB");
            string guidA = AssetDatabase.AssetPathToGUID(pathA);
            string guidB = AssetDatabase.AssetPathToGUID(pathB);

            var profile = new DataToolkitProjectProfile(settings);
            using var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Standalone, new DataToolkitUserStateStore(statePath));
            var staleEntryA = session.Index.GetAssetsForType(typeof(SelectedToolkitTestData)).Single(e => e.Guid == guidA);
            Assert.That(session.SelectAssetEntry(staleEntryA), Is.True);

            // F04: Mismatched route (guidA with incompatible type ManageableHostToolkitTestData) -> Failed, preserves selection!
            string mismatchedRoute = DataToolkitNavigation.FormatAssetRoute(guidA, typeof(ManageableHostToolkitTestData));
            Assert.That(session.TryApplyRouteWithStatus(mismatchedRoute), Is.EqualTo(DataToolkitNavigationStatus.Failed));
            Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidA));
            Assert.That(session.SelectedType, Is.EqualTo(typeof(SelectedToolkitTestData)));

            // Navigate to B so history is [A, B], then delete A and move a distinct asset C onto A's old path!
            Assert.That(session.SelectAssetByPath(pathB), Is.True);
            string pathCInit = CreateAsset("EntryC_Distinct");
            string guidC = AssetDatabase.AssetPathToGUID(pathCInit);
            Assert.That(guidC, Is.Not.EqualTo(guidA));
            Assert.That(AssetDatabase.DeleteAsset(pathA), Is.True);
            Assert.That(AssetDatabase.MoveAsset(pathCInit, pathA), Is.Empty);
            Assert.That(AssetDatabase.AssetPathToGUID(pathA), Is.EqualTo(guidC));
            Assert.That(AssetDatabase.GUIDToAssetPath(guidA), Is.Empty);

            // F03: Passing stale entryA (whose GUID is deleted) MUST NOT select C!
            Assert.That(session.SelectAssetEntry(staleEntryA), Is.False);
            Assert.That(session.SelectedAssetGuid, Is.EqualTo(guidB));

            // F04: GoBack to deleted history entry A clears SelectedAsset cleanly rather than keeping mismatched B or loading C!
            Assert.That(session.GoBack(), Is.True);
            Assert.That(session.SelectedAsset, Is.Null);
            Assert.That(session.SelectedAssetGuid, Is.Empty);
        }

        [Test]
        public void WorkspaceView_PreservesPaletteSelectionAcrossWarmup_PreservesScrollOnReselect_AndUpdatesDiagnosticsOnUnwarmedDelete()
        {
            string pathA = CreateAsset("AlphaPotion");
            string pathB = CreateAsset("AlphaSword");
            var settings = CreateSettings("ViewR2Test");
            var profile = new DataToolkitProjectProfile(settings);

            using var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Embedded, new DataToolkitUserStateStore(statePath));
            using var view = new DataToolkitWorkspaceView(session, isEmbedded: true);

            // 1. F16: DownArrow selects 2nd palette item -> index warmup refresh preserves 2nd item -> Return activates it!
            view.OpenCommandPalette();
            view.PaletteSearchBar.Value = "Alpha";
            view.FlushPendingPaletteQueryIfNeeded();
            Assert.That(view.PaletteResults.Count, Is.GreaterThanOrEqualTo(2));
            string secondGuid = view.PaletteResults[1].AssetEntry?.Guid;
            Assert.That(secondGuid, Is.Not.Null.And.Not.Empty);

            using (var downEvt = KeyDownEvent.GetPooled('\0', KeyCode.DownArrow, EventModifiers.None))
                view.HandlePaletteKeyDownForTests(downEvt);
            Assert.That(view.PaletteSelectedIndex, Is.EqualTo(1));

            // Trigger index update while palette is open -> selection must stay on secondGuid!
            session.Index.NotifyAssetChangesForTests(new[] { pathA }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
            Assert.That(view.PaletteResults[view.PaletteSelectedIndex].AssetEntry?.Guid, Is.EqualTo(secondGuid));

            using (var enterEvt = KeyDownEvent.GetPooled('\n', KeyCode.Return, EventModifiers.None))
                view.HandlePaletteKeyDownForTests(enterEvt);
            Assert.That(view.IsPaletteOpen, Is.False);
            Assert.That(session.SelectedAssetGuid, Is.EqualTo(secondGuid));

            // 2. F17: Re-selecting the exact same asset preserves visible InspectorHost & Session scroll!
            session.InspectorScroll = new Vector2(0f, 342f);
            view.InspectorHost.ScrollPosition = new Vector2(0f, 342f);
            var activeEntry = session.Index.GetAssetsForType(typeof(SelectedToolkitTestData)).Single(e => e.Guid == secondGuid);
            Assert.That(session.SelectAssetEntry(activeEntry), Is.True);
            Assert.That(session.InspectorScroll.y, Is.EqualTo(342f).Within(0.01f));
            Assert.That(view.InspectorHost.ScrollPosition.y, Is.EqualTo(342f).Within(0.01f));

            // 3. F18: Un-warmed type deletion refreshes Diagnostics drawer accurately when scheduled callback executes!
            string unwarmedPath = $"{testRoot}/UnwarmedHost.asset";
            var unwarmedObj = ScriptableObject.CreateInstance<ManageableHostToolkitTestData>();
            AssetDatabase.CreateAsset(unwarmedObj, unwarmedPath);
            AssetDatabase.SaveAssetIfDirty(unwarmedObj);

            using var freshSession = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Embedded, new DataToolkitUserStateStore(statePath));
            using var freshView = new DataToolkitWorkspaceView(freshSession, isEmbedded: true);
            // Stop warmup BEFORE ManageableHostToolkitTestData is indexed, open Diagnostics drawer (initial count = 1).
            freshSession.Index.StopWarmup();
            freshSession.SetDiagnosticsDrawerOpen(true);
            var beforeRow = freshView.DiagnosticsView.CurrentReport.Types.Single(t => t.Type == typeof(ManageableHostToolkitTestData));
            Assert.That(beforeRow.AssetCount, Is.EqualTo(1));

            // Delete asset before its type was ever warmed in AssetIndex -> queued diagnostics refresh MUST update count to 0!
            AssetDatabase.DeleteAsset(unwarmedPath);
            freshSession.Index.NotifyAssetChangesForTests(Array.Empty<string>(), new[] { unwarmedPath }, Array.Empty<string>(), Array.Empty<string>());
            Assert.That(freshView.IsDiagnosticsRefreshQueued, Is.True);
            freshView.FlushPendingDiagnosticsRefreshForTests();

            var afterRow = freshView.DiagnosticsView.CurrentReport.Types.Single(t => t.Type == typeof(ManageableHostToolkitTestData));
            Assert.That(afterRow.AssetCount, Is.Zero,
                "Scheduled diagnostics refresh after un-warmed deletion must update AssetCount to 0.");
        }

        [Test]
        public void Round3Regressions_RejectNonManageablePath_PreserveReadTimeoutState_RecentSubAsset_AndExitGuiBindRecovery()
        {
            var settings = CreateSettings("Round3Regressions");
            var profile = new DataToolkitProjectProfile(settings);

            // 1. R3-04: SelectAssetByPath rejects non-manageable Texture2D inside SearchRoots without mutating active selection.
            string texPath = $"{testRoot}/NotManageable.asset";
            var tex = new Texture2D(2, 2) { name = "NotManageable" };
            AssetDatabase.CreateAsset(tex, texPath);
            AssetDatabase.SaveAssetIfDirty(tex);
            string validPath = CreateAsset("ValidForR304");

            using (var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Standalone, new DataToolkitUserStateStore(statePath)))
            {
                Assert.That(session.SelectAssetByPath(validPath), Is.True);
                Assert.That(session.SelectAssetByPath(texPath), Is.False,
                    "Non-manageable assets inside SearchRoots must be rejected by SelectAssetByPath.");
                Assert.That(session.SelectedAssetPath, Is.EqualTo(validPath));
                Assert.That(session.SelectedType, Is.EqualTo(typeof(SelectedToolkitTestData)));
            }

            // 2. R3-05: Read lock timeout marks scope unverified so subsequent Save after lock release does NOT overwrite disk!
            string r305Path = Path.Combine(tempDir, "r305_read_timeout.json");
            var seed = new DataToolkitUserStateStore(r305Path);
            var seededState = seed.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            seededState.density = (int)DataToolkitListDensity.Cozy;
            DataToolkitUserStateStore.PushRecentGuid(seededState.recentAssetGuids, "keep-recent-guid");
            seed.Save(settings, DataToolkitHostKind.Standalone, seededState);

            var readerStore = new DataToolkitUserStateStore(r305Path) { LockTimeoutOverrideForTests = TimeSpan.FromMilliseconds(50) };
            using var acquired = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            var holdTask = Task.Run(() =>
            {
                using var m = new Mutex(false, readerStore.MutexNameForTests);
                if (m.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    try { acquired.Set(); release.Wait(TimeSpan.FromSeconds(5)); }
                    finally { m.ReleaseMutex(); }
                }
            });
            Assert.That(acquired.Wait(TimeSpan.FromSeconds(5)), Is.True);
            DataToolkitUserScopeState fallback;
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex("Timed out waiting for lock"));
                fallback = readerStore.LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            }
            finally
            {
                release.Set();
                holdTask.Wait(TimeSpan.FromSeconds(5));
            }
            // Now lock is free -> saving unverified fallback must still be skipped!
            readerStore.Save(settings, DataToolkitHostKind.Standalone, fallback);
            Assert.That(readerStore.LastSaveSkippedDueToLockTimeout, Is.True);
            var diskAfter = new DataToolkitUserStateStore(r305Path).LoadOrMigrate(settings, DataToolkitHostKind.Standalone);
            Assert.That(diskAfter.density, Is.EqualTo((int)DataToolkitListDensity.Cozy));
            Assert.That(diskAfter.recentAssetGuids, Contains.Item("keep-recent-guid"));

            // 3. R3-06: Visiting a manageable Child sub-asset inside a manageable Host records its type in Recent and reopens Child!
            string pairPath = $"{testRoot}/R306Pair.asset";
            var hostObj = ScriptableObject.CreateInstance<ManageableHostToolkitTestData>();
            hostObj.name = "R306Host";
            AssetDatabase.CreateAsset(hostObj, pairPath);
            var childObj = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            childObj.name = "R306Child";
            AssetDatabase.AddObjectToAsset(childObj, hostObj);
            EditorUtility.SetDirty(hostObj);
            AssetDatabase.SaveAssetIfDirty(hostObj);
            AssetDatabase.ImportAsset(pairPath, ImportAssetOptions.ForceSynchronousImport);

            using (var recentSession = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Standalone, new DataToolkitUserStateStore(statePath)))
            {
                var childEntry = recentSession.Index.GetAssetsForType(typeof(SelectedToolkitTestData)).Single(e => e.AssetPath == pairPath);
                Assert.That(recentSession.SelectAssetEntry(childEntry), Is.True);
                recentSession.SetRailMode(DataToolkitRailMode.Recent);
                var recentTop = recentSession.GetVisibleAssets().First();
                Assert.That(recentTop.AssetType, Is.EqualTo(typeof(SelectedToolkitTestData)),
                    "Recent rail must preserve exact sub-asset type instead of overriding with Host main type.");
            }

            // 4. R3-08: ExitGUIException thrown once during CanInspect/resolution leaves target recoverable on next SetTarget/Draw!
            var asset = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(validPath);
            var countingInspector = new CountingTestInspector();
            int attempts = 0;
            var flakyExitProvider = new ConditionalTestInspectorProvider(
                obj =>
                {
                    attempts++;
                    if (attempts == 1)
                        throw new TargetInvocationException(new ExitGUIException());
                    return ReferenceEquals(obj, asset);
                },
                _ => countingInspector);
            using var host = new DataToolkitInspectorHost();
            host.Configure(new DataToolkitContext(settings), new IDataToolkitAssetInspectorProvider[] { flakyExitProvider });
            Assert.Throws<ExitGUIException>(() => host.SetTarget(asset, validPath, allowFullInspectorOverride: false));
            // Next safe cycle (same target SetTarget or Draw) binds cleanly instead of being stuck unbound!
            host.SetTarget(asset, validPath, allowFullInspectorOverride: false);
            Assert.That(host.IsActiveInspectorReady, Is.True);
            host.DrawActiveInspectorProtected();
            Assert.That(countingInspector.DrawCount, Is.EqualTo(1));
        }

        [Test]
        public void FinalHolisticAudit_ClosesAllEightImportantAndTwoMinorEdgeCases()
        {
            string pathA = CreateAsset("AuditAlpha");
            string pathB = CreateAsset("AuditBeta");
            var assetA = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(pathA);
            var assetB = AssetDatabase.LoadAssetAtPath<SelectedToolkitTestData>(pathB);

            // 1. R3-05: Second successful read on the SAME Store must NEVER unblock an earlier timeout fallback object!
            string r305InterleavedPath = Path.Combine(tempDir, "r305_interleaved.json");
            var r305Settings = CreateSettings("R305Interleaved");
            var seedStore = new DataToolkitUserStateStore(r305InterleavedPath);
            var seeded = seedStore.LoadOrMigrate(r305Settings, DataToolkitHostKind.Standalone);
            seeded.density = (int)DataToolkitListDensity.Cozy;
            DataToolkitUserStateStore.PushRecentGuid(seeded.recentAssetGuids, "keep-after-second-read");
            seedStore.Save(r305Settings, DataToolkitHostKind.Standalone, seeded);

            var sharedStore = new DataToolkitUserStateStore(r305InterleavedPath) { LockTimeoutOverrideForTests = TimeSpan.FromMilliseconds(50) };
            using var locked = new ManualResetEventSlim(false);
            using var unlock = new ManualResetEventSlim(false);
            var holder = Task.Run(() =>
            {
                using var m = new Mutex(false, sharedStore.MutexNameForTests);
                if (m.WaitOne(TimeSpan.FromSeconds(5)))
                {
                    try { locked.Set(); unlock.Wait(TimeSpan.FromSeconds(5)); }
                    finally { m.ReleaseMutex(); }
                }
            });
            Assert.That(locked.Wait(TimeSpan.FromSeconds(5)), Is.True);
            DataToolkitUserScopeState staleFallback;
            try
            {
                LogAssert.Expect(LogType.Warning, new Regex("Timed out waiting for lock"));
                staleFallback = sharedStore.LoadOrMigrate(r305Settings, DataToolkitHostKind.Standalone);
            }
            finally
            {
                unlock.Set();
                holder.Wait(TimeSpan.FromSeconds(5));
            }
            // Interleave a successful read on the EXACT same store + scopeKey, then try saving staleFallback!
            var healthyRead = sharedStore.LoadOrMigrate(r305Settings, DataToolkitHostKind.Standalone);
            Assert.That(healthyRead.density, Is.EqualTo((int)DataToolkitListDensity.Cozy));
            sharedStore.Save(r305Settings, DataToolkitHostKind.Standalone, staleFallback);
            Assert.That(sharedStore.LastSaveSkippedDueToLockTimeout, Is.True);
            var reloaded = new DataToolkitUserStateStore(r305InterleavedPath).LoadOrMigrate(r305Settings, DataToolkitHostKind.Standalone);
            Assert.That(reloaded.density, Is.EqualTo((int)DataToolkitListDensity.Cozy));
            Assert.That(reloaded.recentAssetGuids, Contains.Item("keep-after-second-read"));

            // 2. R3-08: Full DataToolkitWorkspaceView header stays synced with B when B's first SetTarget throws ExitGUI
            //    and later commits solely via OnInspectorImGui without re-selecting B!
            int bAttempts = 0;
            var inspectorB = new CountingTestInspector();
            var flakyBProvider = new ConditionalTestInspectorProvider(
                obj =>
                {
                    if (ReferenceEquals(obj, assetB))
                    {
                        bAttempts++;
                        if (bAttempts == 1)
                            throw new TargetInvocationException(new ExitGUIException());
                        return true;
                    }
                    return false;
                },
                _ => inspectorB);
            var viewSettings = CreateSettings("R308ViewHeaderSync");
            var viewProfile = new DataToolkitProjectProfile(viewSettings, assetInspectorProviders: new IDataToolkitAssetInspectorProvider[] { flakyBProvider });
            using (var viewSession = new DataToolkitWorkspaceSession(viewProfile, DataToolkitHostKind.Standalone, new DataToolkitUserStateStore(Path.Combine(tempDir, "r308.json"))))
            using (var view = new DataToolkitWorkspaceView(viewSession, isEmbedded: false))
            {
                Assert.That(viewSession.SelectAssetByPath(pathA), Is.True);
                Assert.Throws<ExitGUIException>(() => viewSession.SelectAssetByPath(pathB));
                // Trigger ONLY the host's deferred draw commit without re-selecting B!
                view.InspectorHost.DrawActiveInspectorProtected();
                Assert.That(view.InspectorHost.ActiveTargetAsset, Is.SameAs(assetB));
                Assert.That(inspectorB.DrawCount, Is.EqualTo(1));
                var nameLabel = view.Q<Label>(className: "ze-dt-inspector-header__name");
                Assert.That(nameLabel.text, Is.EqualTo(assetB.name));
                Assert.That(nameLabel.tooltip, Is.EqualTo(pathB));
            }

            // 3. R3-04: SelectAssetEntry rejects entries whose type is not registered in the active profile!
            string unregisteredPath = $"{testRoot}/UnregisteredHost.asset";
            var unregisteredObj = ScriptableObject.CreateInstance<ToolkitHostTestData>();
            AssetDatabase.CreateAsset(unregisteredObj, unregisteredPath);
            AssetDatabase.SaveAssetIfDirty(unregisteredObj);
            var settingsWithHost = CreateSettings("R304WithHost").WithAdditionalManageableTypes(new[] { typeof(ToolkitHostTestData) });
            var settingsWithoutHost = CreateSettings("R304WithoutHost");
            using (var session = new DataToolkitWorkspaceSession(
                       new DataToolkitProjectProfile(settingsWithHost),
                       DataToolkitHostKind.Standalone,
                       new DataToolkitUserStateStore(Path.Combine(tempDir, "r304.json"))))
            {
                var hostEntry = new DataToolkitAssetEntry(
                    AssetDatabase.AssetPathToGUID(unregisteredPath),
                    unregisteredPath,
                    typeof(ToolkitHostTestData),
                    string.Empty);
                Assert.That(session.SelectAssetEntry(hostEntry), Is.True,
                    "Explicitly registered ToolkitHostTestData should be selectable under settingsWithHost.");
                session.Initialize(new DataToolkitProjectProfile(settingsWithoutHost));
                Assert.That(session.SelectAssetEntry(hostEntry), Is.False,
                    "SelectAssetEntry must reject types not registered in the active profile.");
                var tex = new Texture2D(2, 2);
                string texPath = $"{testRoot}/NonManageableTexEntry.asset";
                AssetDatabase.CreateAsset(tex, texPath);
                AssetDatabase.SaveAssetIfDirty(tex);
                var nullTypeTexEntry = new DataToolkitAssetEntry(AssetDatabase.AssetPathToGUID(texPath), texPath, null, string.Empty);
                Assert.That(session.SelectAssetEntry(nullTypeTexEntry), Is.False,
                    "SelectAssetEntry with null AssetType must reject non-manageable assets.");
            }

            // 4. R3-06: Ctrl+K empty query preserves visited sub-asset type and Enter selects the sub-asset!
            string subPairPath = $"{testRoot}/R306PalettePair.asset";
            var pairHost = ScriptableObject.CreateInstance<ManageableHostToolkitTestData>();
            pairHost.name = "PairHostMain";
            AssetDatabase.CreateAsset(pairHost, subPairPath);
            var pairChild = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            pairChild.name = "PairChildSub";
            AssetDatabase.AddObjectToAsset(pairChild, pairHost);
            EditorUtility.SetDirty(pairHost);
            AssetDatabase.SaveAssetIfDirty(pairHost);
            AssetDatabase.ImportAsset(subPairPath, ImportAssetOptions.ForceSynchronousImport);

            var subSettings = CreateSettings("R306PaletteSub");
            using (var subSession = new DataToolkitWorkspaceSession(
                       new DataToolkitProjectProfile(subSettings),
                       DataToolkitHostKind.Standalone,
                       new DataToolkitUserStateStore(Path.Combine(tempDir, "r306_pal.json"))))
            using (var subView = new DataToolkitWorkspaceView(subSession, isEmbedded: false))
            {
                var hostEntry = subSession.Index.GetAssetsForType(typeof(ManageableHostToolkitTestData)).Single(e => e.AssetPath == subPairPath);
                var childEntry = subSession.Index.GetAssetsForType(typeof(SelectedToolkitTestData)).Single(e => e.AssetPath == subPairPath);
                Assert.That(subSession.SelectAssetEntry(hostEntry), Is.True);
                Assert.That(subSession.SelectAssetEntry(childEntry), Is.True);

                subView.OpenCommandPalette();
                Assert.That(subView.PaletteResults.Count, Is.GreaterThanOrEqualTo(2));
                Assert.That(subView.PaletteResults[0].AssetEntry.AssetType, Is.EqualTo(typeof(SelectedToolkitTestData)),
                    "Top empty-query Ctrl+K recent item must preserve visited sub-asset type.");
                Assert.That(subView.PaletteResults[1].AssetEntry.AssetType, Is.EqualTo(typeof(ManageableHostToolkitTestData)),
                    "Second empty-query Ctrl+K recent item must preserve main type without collapsing duplicate GUIDs.");

                subView.ConfirmPaletteSelectionForTests();
                Assert.That(subSession.SelectedType, Is.EqualTo(typeof(SelectedToolkitTestData)));
                Assert.That(subSession.SelectedAsset, Is.InstanceOf<SelectedToolkitTestData>());
            }

            // 5. R3-12: Disappeared explicit Ctrl+K selection stays -1 across TWO consecutive same-query refreshes!
            string delTargetPath = CreateAsset("PalRepeatTargetB");
            string keepTargetPath = CreateAsset("PalRepeatTargetA");
            using (var palSession = new DataToolkitWorkspaceSession(
                       new DataToolkitProjectProfile(CreateSettings("R312Repeat")),
                       DataToolkitHostKind.Standalone,
                       new DataToolkitUserStateStore(Path.Combine(tempDir, "r312.json"))))
            using (var palView = new DataToolkitWorkspaceView(palSession, isEmbedded: false))
            {
                palSession.Index.EnsureAllTypesIndexedSync();
                palView.OpenCommandPalette();
                palView.PaletteSearchBar.Value = "PalRepeatTarget";
                palView.FlushPendingPaletteQueryIfNeeded();
                Assert.That(palView.PaletteResults.Count, Is.GreaterThanOrEqualTo(2));

                using (var downEvt = KeyDownEvent.GetPooled('\0', KeyCode.DownArrow, EventModifiers.None))
                    palView.HandlePaletteKeyDownForTests(downEvt);
                Assert.That(palView.PaletteSelectedIndex, Is.EqualTo(1));
                string chosenPath = palView.PaletteResults[1].AssetEntry.AssetPath;

                // Delete selected item and trigger TWO consecutive refreshes on the exact same query!
                AssetDatabase.DeleteAsset(chosenPath);
                palSession.Index.NotifyAssetChangesForTests(Array.Empty<string>(), new[] { chosenPath }, Array.Empty<string>(), Array.Empty<string>());
                Assert.That(palView.PaletteSelectedIndex, Is.EqualTo(-1), "First refresh must clear lost selection to -1.");
                palSession.Index.NotifyAssetChangesForTests(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
                // Force a second same-query preserveSelection refresh directly
                var refreshPal = typeof(DataToolkitWorkspaceView).GetMethod("RefreshPaletteResults", BindingFlags.Instance | BindingFlags.NonPublic);
                refreshPal.Invoke(palView, new object[] { "PalRepeatTarget", true });
                Assert.That(palView.PaletteSelectedIndex, Is.EqualTo(-1), "Second same-query refresh must NOT jump back to index 0.");

                var beforeEnter = palSession.SelectedAsset;
                using (var enterEvt = KeyDownEvent.GetPooled('\n', KeyCode.Return, EventModifiers.None))
                    palView.HandlePaletteKeyDownForTests(enterEvt);
                Assert.That(palSession.SelectedAsset, Is.SameAs(beforeEnter), "Enter with lost selection (-1) must not open an unintended item.");
                Assert.That(File.Exists(keepTargetPath), Is.True);
            }

            // 6. R3-09: Default profile factory throwing wrapped ExitGUI propagates cleanly and never widens to Assets!
            var prevDefaultFactory = DataToolkitProjectRegistry.SnapshotDefaultProfileFactoryForTests();
            try
            {
                DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(() =>
                    throw new TargetInvocationException(new ExitGUIException()));
                Assert.Throws<ExitGUIException>(() =>
                    DataToolkitProjectRegistry.TryCreateDefaultProfileForNavigation(out _));

                LogAssert.Expect(LogType.Exception, new Regex("SimulatedFactoryFailure"));
                DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(() =>
                    throw new InvalidOperationException("SimulatedFactoryFailure"));
                Assert.That(DataToolkitProjectRegistry.TryCreateDefaultProfileForNavigation(out var failedProfile), Is.False,
                    "Failing registered default factory must fail closed instead of widening SearchRoots to all Assets.");
                Assert.That(failedProfile, Is.Null);
            }
            finally
            {
                DataToolkitProjectRegistry.RestoreDefaultProfileFactoryForTests(prevDefaultFactory);
            }

            // 7. R3-13 Minor: Unwarmed container in-place sub-asset removal refreshes Diagnostics count to 0!
            string inPlaceRoot = testRoot + "/UnwarmedInPlace";
            AssetDatabase.CreateFolder(testRoot, "UnwarmedInPlace");
            string inPlacePath = inPlaceRoot + "/Container.asset";
            var inPlaceHost = ScriptableObject.CreateInstance<ManageableHostToolkitTestData>();
            AssetDatabase.CreateAsset(inPlaceHost, inPlacePath);
            var inPlaceChild = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            AssetDatabase.AddObjectToAsset(inPlaceChild, inPlaceHost);
            EditorUtility.SetDirty(inPlaceHost);
            AssetDatabase.SaveAssetIfDirty(inPlaceHost);
            AssetDatabase.ImportAsset(inPlacePath, ImportAssetOptions.ForceSynchronousImport);

            var inPlaceSettings = new DataToolkitProjectSettings(
                projectId: "R313UnwarmedInPlace",
                windowTitle: "R313 Test",
                menuPath: "Window/R313",
                editorPrefsPrefix: "ZGS_R313Unwarmed_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                searchRoots: new[] { inPlaceRoot },
                excludedPaths: Array.Empty<string>());
            using (var diagSession = new DataToolkitWorkspaceSession(
                       new DataToolkitProjectProfile(inPlaceSettings),
                       DataToolkitHostKind.Standalone,
                       new DataToolkitUserStateStore(Path.Combine(tempDir, "r313_inplace.json"))))
            using (var diagView = new DataToolkitWorkspaceView(diagSession, isEmbedded: false))
            {
                // Stop background warmup while SelectedToolkitTestData is NOT yet warmed!
                var stopWarmup = typeof(DataToolkitAssetIndex).GetMethod("StopWarmup", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                Assert.That(stopWarmup, Is.Not.Null);
                stopWarmup.Invoke(diagSession.Index, null);
                diagSession.Index.GetAssetsForType(typeof(ManageableHostToolkitTestData));
                Assert.That(diagSession.Index.IsWarmupComplete, Is.False);

                diagSession.SetDiagnosticsDrawerOpen(true);
                var beforeRow = diagView.DiagnosticsView.CurrentReport.Types.Single(t => t.Type == typeof(SelectedToolkitTestData));
                Assert.That(beforeRow.AssetCount, Is.EqualTo(1));

                // Remove sub-asset in-place (container file still exists -> reported in importedAssets!)
                Object.DestroyImmediate(inPlaceChild, allowDestroyingAssets: true);
                EditorUtility.SetDirty(inPlaceHost);
                AssetDatabase.SaveAssetIfDirty(inPlaceHost);
                AssetDatabase.ImportAsset(inPlacePath, ImportAssetOptions.ForceSynchronousImport);
                diagSession.Index.NotifyAssetChangesForTests(new[] { inPlacePath }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());

                diagView.FlushPendingDiagnosticsRefreshForTests();
                var afterRow = diagView.DiagnosticsView.CurrentReport.Types.Single(t => t.Type == typeof(SelectedToolkitTestData));
                Assert.That(afterRow.AssetCount, Is.EqualTo(0),
                    "In-place sub-asset removal while index warmup is incomplete must still refresh Diagnostics count to 0.");
            }
        }

        [Test]
        public void EmbeddedWindow_CreatesEmbeddedHostKindSession_AndPreservesUitkInspectorScrollOnDisable()
        {
            string path = CreateAsset("ScrollTarget");
            var settings = CreateSettings("EmbeddedHostKindTest");
            var profile = new DataToolkitProjectProfile(settings);

            var embedded = DataToolkitWindow.CreateEmbedded(profile, () => { });
            try
            {
                Assert.That(embedded.Session.HostKind, Is.EqualTo(DataToolkitHostKind.Embedded),
                    "CreateEmbedded must initialize an Embedded session without touching Standalone scope.");

                // Simulate UITK InspectorHost scroll mutation without touching legacy IMGUI compat field.
                Assert.That(embedded.Session.SelectAssetByPath(path), Is.True);
                embedded.Session.InspectorScroll = new Vector2(0f, 342f);
            }
            finally
            {
                Object.DestroyImmediate(embedded);
            }

            // Closing window must NOT clobber real UITK InspectorScroll back to (0, 0).
            Assert.That(EditorPrefs.GetFloat(settings.PrefKey("InspectorScrollY"), -1f), Is.EqualTo(342f).Within(0.01f));
        }

        [Test]
        public void WorkspaceView_ClampsExtremeColumnWidths_FlushesPaletteEnter_AndDefersDiagnosticsOnAssetChange()
        {
            string pathA = CreateAsset("AlphaPotion");
            string pathB = CreateAsset("ZebraElixir");
            var settings = CreateSettings("ViewTest");
            var profile = new DataToolkitProjectProfile(settings);

            using var session = new DataToolkitWorkspaceSession(profile, DataToolkitHostKind.Embedded, new DataToolkitUserStateStore(statePath));
            using var view = new DataToolkitWorkspaceView(session, isEmbedded: true);

            // 1. Extreme saved column widths (420 + 480) at 870px must clamp jointly so Inspector retains >= 320px!
            session.SetColumnWidths(420f, 480f, persist: false);
            view.ApplyWorkspaceWidth(870f, lockWidth: true);
            Assert.That(view.ResponsiveTier, Is.EqualTo(DataToolkitResponsiveTier.Wide));
            float typeW = view.Q("ze-dt-type-rail").style.width.value.value;
            float assetW = view.Q("ze-dt-asset-pane").style.width.value.value;
            float remainingInspector = 870f - typeW - assetW - 10f;
            Assert.That(remainingInspector, Is.GreaterThanOrEqualTo(DataToolkitWorkspaceView.MinInspectorPaneWidth - 0.1f),
                "Inspector pane must keep at least 320px at 870px even when saved sidebars total 900px.");

            // Collapsing left rail hides type rail, shows searchable medium type picker & expand-rail action, and keeps asset + inspector visible.
            session.SetLeftRailCollapsed(true);
            Assert.That(view.Q("ze-dt-type-rail").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(view.Q("ze-dt-medium-type-bar").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(view.Q("ze-dt-expand-rail-btn").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(view.Q<Button>("ze-dt-medium-type-picker"), Is.Not.Null);
            Assert.That(view.Q("ze-dt-inspector-pane").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            var pickerOptions = view.BuildMediumTypePickerOptions();
            var filteredPicker = ZeTypePickerPopup.FilterOptions(pickerOptions, nameof(SelectedToolkitTestData));
            Assert.That(filteredPicker.Any(opt => ReferenceEquals(opt.Payload, typeof(SelectedToolkitTestData))), Is.True,
                "Searchable type picker must expose fuzzy-filterable options for manageable types.");
            session.SetLeftRailCollapsed(false);

            // Wide tier stays active at 740px (e.g. embedded inside Dashboard) so the searchable left type column remains visible!
            view.ApplyWorkspaceWidth(740f, lockWidth: true);
            Assert.That(view.ResponsiveTier, Is.EqualTo(DataToolkitResponsiveTier.Wide));
            Assert.That(view.Q("ze-dt-type-rail").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            float wideTypeW = view.Q("ze-dt-type-rail").style.width.value.value;
            float wideAssetW = view.Q("ze-dt-asset-pane").style.width.value.value;
            Assert.That(740f - wideTypeW - wideAssetW - 10f, Is.GreaterThanOrEqualTo(DataToolkitWorkspaceView.MinInspectorPaneWidth - 0.1f));

            // Medium tier (520..699) hides left rail and shows searchable type picker bar.
            view.ApplyWorkspaceWidth(620f, lockWidth: true);
            Assert.That(view.ResponsiveTier, Is.EqualTo(DataToolkitResponsiveTier.Medium));
            Assert.That(view.Q("ze-dt-type-rail").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(view.Q("ze-dt-medium-type-bar").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(view.Q("ze-dt-expand-rail-btn").style.display.value, Is.EqualTo(DisplayStyle.None));
            Assert.That(view.Q("ze-dt-asset-pane").style.display.value, Is.EqualTo(DisplayStyle.Flex));

            // Narrow tier (<520) switches to single-pane drill-down.
            view.ApplyWorkspaceWidth(480f, lockWidth: true);
            Assert.That(view.ResponsiveTier, Is.EqualTo(DataToolkitResponsiveTier.Narrow));

            // Duplicate asset context action creates a sibling copy and selects it.
            session.SelectType(typeof(SelectedToolkitTestData));
            var entryA = session.GetVisibleAssets().First(a => string.Equals(a.AssetPath, pathA, StringComparison.OrdinalIgnoreCase));
            string duplicatedPath = view.DuplicateAssetEntry(entryA);
            Assert.That(duplicatedPath, Is.Not.Null.And.Not.Empty);
            Assert.That(duplicatedPath, Is.Not.EqualTo(pathA));
            Assert.That(AssetDatabase.LoadMainAssetAtPath(duplicatedPath), Is.InstanceOf<SelectedToolkitTestData>());
            Assert.That(session.SelectedAssetPath, Is.EqualTo(duplicatedPath));

            // 2. Command palette Enter within debounce window flushes current query synchronously instead of opening stale result!
            view.OpenCommandPalette();
            Assert.That(view.IsPaletteOpen, Is.True);
            view.PaletteSearchBar.Value = "AlphaPotion";
            view.FlushPendingPaletteQueryIfNeeded();
            Assert.That(view.PaletteResults.First().AssetEntry?.FileName, Is.EqualTo("AlphaPotion"));
            // Immediately change query to ZebraElixir (still inside 45ms debounce) and confirm -> must select ZebraElixir!
            view.PaletteSearchBar.Value = "ZebraElixir";
            view.ConfirmPaletteSelectionForTests();
            Assert.That(view.IsPaletteOpen, Is.False);
            Assert.That(session.SelectedAssetPath, Is.EqualTo(pathB));

            // 3. Diagnostics drawer queues deferred incremental refresh on asset change rather than running synchronously.
            session.SetDiagnosticsDrawerOpen(true);
            Assert.That(view.Q("ze-dt-diagnostics-drawer").style.display.value, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(view.Q("ze-dt-diagnostics-drawer").childCount, Is.EqualTo(1));
            session.Index.NotifyAssetChangesForTests(new[] { pathA }, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>());
            Assert.That(view.IsDiagnosticsRefreshQueued, Is.True,
                "Asset import must coalesce diagnostics refresh asynchronously instead of rebuilding synchronously.");
            session.SetDiagnosticsDrawerOpen(false);
            Assert.That(view.IsDiagnosticsRefreshQueued, Is.False,
                "Closing diagnostics drawer must cancel pending scheduled refresh.");

            // Asset list uses fixed-height virtualization (O(visible) elements even for large lists).
            Assert.That(view.AssetListView.virtualizationMethod, Is.EqualTo(CollectionVirtualizationMethod.FixedHeight));
        }

        [Test]
        public void WorkspacePanel_ImplementsVisualElementPanelContract_AndCreatesEmbeddedSession()
        {
            var settings = CreateSettings("PanelContract");
            var profile = new DataToolkitProjectProfile(settings);
            var host = ScriptableObject.CreateInstance<DataToolkitEmbeddedLayoutTestWindow>();
            try
            {
                using var panel = new DataToolkitWorkspacePanel(() => profile);
                Assert.That(panel, Is.InstanceOf<IEditorWorkspaceVisualElementPanel>());
                var ctx = new EditorWorkspacePanelContext(host, "test.module", "data-manager", (_, _) => false);
                panel.Activate(ctx);
                VisualElement view = panel.CreateWorkspaceView(ctx);
                Assert.That(view, Is.Not.Null);
                Assert.That(view.ClassListContains("ze-dt-root"), Is.True);

                var embeddedField = typeof(DataToolkitWorkspacePanel).GetField("embeddedView", BindingFlags.Instance | BindingFlags.NonPublic);
                var embeddedWindow = (DataToolkitWindow)embeddedField.GetValue(panel);
                Assert.That(embeddedWindow.Session.HostKind, Is.EqualTo(DataToolkitHostKind.Embedded));
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        private string CreateAsset(string name) => CreateAssetInFolder(testRoot, name);

        private static string CreateAssetInFolder(string folder, string name)
        {
            string path = $"{folder}/{name}.asset";
            var asset = ScriptableObject.CreateInstance<SelectedToolkitTestData>();
            asset.name = name;
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssetIfDirty(asset);
            return path;
        }

        private DataToolkitProjectSettings CreateSettings(string projectId)
        {
            string prefix = "ZGS_DT3_" + projectId + "_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            createdPrefPrefixes.Add(prefix);
            return new DataToolkitProjectSettings(
                projectId: projectId,
                windowTitle: projectId,
                menuPath: "Window/" + projectId,
                editorPrefsPrefix: prefix,
                searchRoots: new[] { testRoot },
                excludedPaths: Array.Empty<string>(),
                defaultInspectorMode: DataToolkitDefaultInspectorMode.FullInspector);
        }

        private sealed class DualCommandAndLegacyHeaderProvider : IDataToolkitHeaderActionProvider, IDataToolkitCommandProvider
        {
            public int Order => 0;
            public bool IsVisible(DataToolkitContext context) => true;
            public void DrawHeaderActions(DataToolkitContext context) { }
            public IEnumerable<DataToolkitCommand> GetCommands(DataToolkitContext context)
            {
                yield return new DataToolkitCommand(
                    "dual.load-all",
                    new EditorWorkspaceAction(new GUIContent("加载全部"), () => { }, EditorWorkspaceActionSafety.ReadOnly, EditorWorkspaceActionStyle.Primary),
                    DataToolkitCommandSlot.HeaderPrimary);
            }
        }

        private sealed class LegacyOnlyHeaderProvider : IDataToolkitHeaderActionProvider
        {
            public int Order => 10;
            public bool IsVisible(DataToolkitContext context) => true;
            public void DrawHeaderActions(DataToolkitContext context) { }
        }

        private sealed class ThrowingCommandProvider : IDataToolkitCommandProvider
        {
            public int Order => 5;
            public IEnumerable<DataToolkitCommand> GetCommands(DataToolkitContext context) =>
                throw new InvalidOperationException("Simulated command error");
        }

        private sealed class FakeFavoritesService : IDataToolkitFavoritesService
        {
            private readonly HashSet<string> guids = new(StringComparer.OrdinalIgnoreCase);
            public event Action Changed;
            public bool IsFavorited(string assetGuid) => !string.IsNullOrEmpty(assetGuid) && guids.Contains(assetGuid);
            public IReadOnlyCollection<string> GetFavoritedGuids() => guids;
            public bool ToggleFavorite(Object asset, out bool isNowFavorited, out string statusMessage)
            {
                string path = AssetDatabase.GetAssetPath(asset);
                return ToggleFavoriteByPath(path, out isNowFavorited, out statusMessage);
            }
            public bool ToggleFavoriteByPath(string assetPath, out bool isNowFavorited, out string statusMessage)
            {
                string guid = AssetDatabase.AssetPathToGUID(assetPath);
                if (!guids.Add(guid))
                {
                    guids.Remove(guid);
                    isNowFavorited = false;
                    statusMessage = "removed";
                }
                else
                {
                    isNowFavorited = true;
                    statusMessage = "added";
                }
                Changed?.Invoke();
                return true;
            }
        }

        private sealed class ConditionalTestInspectorProvider : IDataToolkitAssetInspectorProvider
        {
            private readonly Func<Object, bool> predicate;
            private readonly Func<DataToolkitContext, IAssetInspector> factory;
            public ConditionalTestInspectorProvider(Func<Object, bool> predicate, Func<DataToolkitContext, IAssetInspector> factory)
            {
                this.predicate = predicate;
                this.factory = factory;
            }
            public int Order => 0;
            public bool CanInspect(DataToolkitContext context, Object asset) => asset != null && predicate(asset);
            public IAssetInspector CreateInspector(DataToolkitContext context) => factory(context);
        }

        private sealed class CountingTestInspector : IAssetInspector
        {
            public int DrawCount { get; private set; }
            public Object Target { get; private set; }
            public bool CanInspect(Object asset) => asset != null;
            public void SetTarget(Object asset) => Target = asset;
            public void Draw() => DrawCount++;
            public void Dispose() => Target = null;
        }

        private sealed class ThrowingDrawInspector : IAssetInspector
        {
            public bool CanInspect(Object asset) => asset != null;
            public void SetTarget(Object asset) { }
            public void Draw() => throw new InvalidOperationException("Simulated draw exception");
            public void Dispose() { }
        }

        private sealed class MidDrawSwapInspector : IAssetInspector
        {
            private readonly Action onDraw;
            public MidDrawSwapInspector(Action onDraw) => this.onDraw = onDraw;
            public bool CanInspect(Object asset) => asset != null;
            public void SetTarget(Object asset) { }
            public void Draw() => onDraw?.Invoke();
            public void Dispose() { }
        }

        private sealed class ExitGuiInspectorProvider : IDataToolkitAssetInspectorProvider
        {
            private readonly bool wrapInTargetInvocation;
            public ExitGuiInspectorProvider(bool wrapInTargetInvocation) => this.wrapInTargetInvocation = wrapInTargetInvocation;
            public int Order => 0;
            public bool CanInspect(DataToolkitContext context, Object asset) => asset != null;
            public IAssetInspector CreateInspector(DataToolkitContext context) => new ExitGuiThrowingInspector(wrapInTargetInvocation);
        }

        private sealed class ExitGuiThrowingInspector : IAssetInspector
        {
            private readonly bool wrap;
            public ExitGuiThrowingInspector(bool wrap) => this.wrap = wrap;
            public bool CanInspect(Object asset) => asset != null;
            public void SetTarget(Object asset) { }
            public void Draw()
            {
                var exit = new ExitGUIException();
                if (wrap)
                    throw new TargetInvocationException(exit);
                throw exit;
            }
            public void Dispose() { }
        }

        private sealed class ExitGuiToolbarProvider : IDataToolkitToolbarProvider
        {
            public int Order => 0;
            public bool IsVisible(DataToolkitContext context) => throw new TargetInvocationException(new ExitGUIException());
            public void DrawToolbar(DataToolkitContext context) { }
        }

        private sealed class ExitGuiCommandProvider : IDataToolkitCommandProvider
        {
            public int Order => 0;
            public IEnumerable<DataToolkitCommand> GetCommands(DataToolkitContext context) =>
                throw new TargetInvocationException(new ExitGUIException());
        }

        private sealed class ExitGuiCanInspectProvider : IDataToolkitAssetInspectorProvider
        {
            public int Order => 0;
            public bool CanInspect(DataToolkitContext context, Object asset) =>
                throw new TargetInvocationException(new ExitGUIException());
            public IAssetInspector CreateInspector(DataToolkitContext context) => null;
        }
    }
}
