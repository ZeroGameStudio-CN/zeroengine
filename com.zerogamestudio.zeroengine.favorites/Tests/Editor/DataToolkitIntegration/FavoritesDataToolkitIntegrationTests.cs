using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Favorites.Editor;
using ZGS.DataToolkit.Editor;
using Object = UnityEngine.Object;

namespace ZeroEngine.Favorites.DataToolkit.Integration.Tests
{
    [TestFixture]
    public sealed class FavoritesDataToolkitIntegrationTests
    {
        private string _tempDir;
        private string _storePath;
        private string _assetRoot;
        private string _folderName;
        private string _outsideRoot;
        private string _outsideFolderName;
        private Object _previousSelection;

        [SetUp]
        public void SetUp()
        {
            _previousSelection = Selection.activeObject;
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 10);
            _tempDir = Path.Combine(Path.GetTempPath(), "ZeFavDtIntegration_" + suffix);
            Directory.CreateDirectory(_tempDir);
            _storePath = Path.Combine(_tempDir, "favorites.json");

            _folderName = "__ZeFavDtInt_" + suffix;
            _assetRoot = "Assets/" + _folderName;
            _outsideFolderName = "__ZeFavDtIntOut_" + suffix;
            _outsideRoot = "Assets/" + _outsideFolderName;
            AssetDatabase.CreateFolder("Assets", _folderName);
            AssetDatabase.CreateFolder("Assets", _outsideFolderName);
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = _previousSelection;
            if (!string.IsNullOrEmpty(_assetRoot) && AssetDatabase.IsValidFolder(_assetRoot))
                AssetDatabase.DeleteAsset(_assetRoot);
            if (!string.IsNullOrEmpty(_outsideRoot) && AssetDatabase.IsValidFolder(_outsideRoot))
                AssetDatabase.DeleteAsset(_outsideRoot);
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }

        [Test]
        public void WorkerThreadStoreUpdate_NeverInvokesChangedOffMainThread_AndStopsAfterDispose()
        {
            var store = new FavoritesStore(_storePath);
            var tex = CreateTestTexture(_assetRoot, "WorkerTex");
            var entry = store.AddObject(tex);
            Assert.That(entry, Is.Not.Null);

            int mainThreadId = Thread.CurrentThread.ManagedThreadId;
            int callbackCount = 0;
            int callbackThreadId = -1;

            using var integration = new FavoritesDataToolkitIntegration(store);
            integration.Changed += () =>
            {
                callbackCount++;
                callbackThreadId = Thread.CurrentThread.ManagedThreadId;
            };

            // Mutate metadata from a worker thread -> must NOT invoke Changed synchronously on worker thread!
            var worker = Task.Run(() => store.SetNote(entry.id, "FromWorker"));
            Assert.That(worker.Wait(TimeSpan.FromSeconds(5)), Is.True);
            Assert.That(callbackCount, Is.Zero, "Changed must never fire off the main thread.");
            Assert.That(integration.HasPendingMainThreadNotification, Is.True);

            // Draining on main thread fires Changed on main thread.
            integration.PumpMainThreadNotificationsForTests();
            Assert.That(callbackCount, Is.EqualTo(1));
            Assert.That(callbackThreadId, Is.EqualTo(mainThreadId));
            Assert.That(integration.HasPendingMainThreadNotification, Is.False);

            // After Dispose, worker updates are ignored and never fire Changed.
            integration.Dispose();
            var worker2 = Task.Run(() => store.SetNote(entry.id, "AfterDispose"));
            Assert.That(worker2.Wait(TimeSpan.FromSeconds(5)), Is.True);
            integration.PumpMainThreadNotificationsForTests();
            Assert.That(callbackCount, Is.EqualTo(1));
        }

        [Test]
        public void OfflineAssetReappearing_HealsIsFavoritedCacheAndPreservesNote()
        {
            var store = new FavoritesStore(_storePath);
            var tex = CreateTestTexture(_assetRoot, "OfflineHealTex");
            string texPath = AssetDatabase.GetAssetPath(tex);
            string texGuid = AssetDatabase.AssetPathToGUID(texPath);
            Assert.That(AssetIdentityUtility.TryCaptureFromPath(texPath, out _, out long mainLocalId, out _, out _, out _, out _), Is.True);

            var entry = store.AddObject(tex);
            Assert.That(store.SetNote(entry.id, "KeepMyNote"), Is.True);

            bool simulateOffline = true;
            using var integration = new FavoritesDataToolkitIntegration(
                store,
                path => simulateOffline
                    ? (false, string.Empty, 0L)
                    : (true, texGuid, mainLocalId));

            // While offline, IsFavorited returns false without poisoning the cache permanently.
            Assert.That(integration.IsFavorited(texGuid), Is.False);

            // Asset reappears without touching FavoritesStore -> NotifyAssetPathsChanged + IsFavorited heals to true!
            simulateOffline = false;
            integration.NotifyAssetPathsChanged(texPath);
            Assert.That(integration.IsFavorited(texGuid), Is.True,
                "Restored asset must immediately report IsFavorited=true so display and toggle stay consistent.");
            Assert.That(store.GetEntry(entry.id).note, Is.EqualTo("KeepMyNote"));
        }

        [Test]
        public void MainGuidCache_ZeroLoadsForUnfavoritedGuids_AndZeroReloadsOnMetadataEdits()
        {
            var store = new FavoritesStore(_storePath);
            var favGuids = new List<string>();
            var entryIds = new List<string>();
            var mainIdsByPath = new Dictionary<string, (string Guid, long LocalId)>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < 12; i++)
            {
                var tex = CreateTestTexture(_assetRoot, "Fav_" + i);
                string path = AssetDatabase.GetAssetPath(tex);
                string guid = AssetDatabase.AssetPathToGUID(path);
                Assert.That(AssetIdentityUtility.TryCaptureFromPath(path, out _, out long localId, out _, out _, out _, out _), Is.True);
                mainIdsByPath[path] = (guid, localId);
                var entry = store.AddObject(tex);
                favGuids.Add(guid);
                entryIds.Add(entry.id);
            }

            int resolverCalls = 0;
            using var integration = new FavoritesDataToolkitIntegration(
                store,
                path =>
                {
                    resolverCalls++;
                    return mainIdsByPath.TryGetValue(path, out var info)
                        ? (true, info.Guid, info.LocalId)
                        : (false, string.Empty, 0L);
                });

            // 1. Querying 50 un-favorited GUIDs triggers ZERO main-asset resolutions!
            for (int i = 0; i < 50; i++)
                Assert.That(integration.IsFavorited(Guid.NewGuid().ToString("N")), Is.False);
            Assert.That(resolverCalls, Is.Zero, "Un-favorited GUIDs must never trigger main-asset loads.");

            // 2. Prime cache once for all 12 favorited GUIDs -> at most 12 resolutions (O(N), not O(N^2)).
            for (int i = 0; i < favGuids.Count; i++)
                Assert.That(integration.IsFavorited(favGuids[i]), Is.True);
            Assert.That(resolverCalls, Is.EqualTo(12));

            // 3. Metadata edit (SetNote) + re-querying all 12 favorited GUIDs -> ZERO additional asset loads!
            Assert.That(store.SetNote(entryIds[0], "UpdatedNote"), Is.True);
            integration.PumpMainThreadNotificationsForTests();
            for (int i = 0; i < favGuids.Count; i++)
                Assert.That(integration.IsFavorited(favGuids[i]), Is.True);
            Assert.That(resolverCalls, Is.EqualTo(12), "Metadata edits must not reload cached main asset identities.");
            // 4. R3-11: Non-ScriptableObject favorites (Textures/Prefabs) trigger ZERO main-asset loads in GetFavoritedGuids!
            int beforeColdGet = resolverCalls;
            var freshIntegration = new FavoritesDataToolkitIntegration(
                store,
                path =>
                {
                    resolverCalls++;
                    return mainIdsByPath.TryGetValue(path, out var info)
                        ? (true, info.Guid, info.LocalId)
                        : (false, string.Empty, 0L);
                });
            try
            {
                var dataFavGuids = freshIntegration.GetFavoritedGuids();
                Assert.That(dataFavGuids, Is.Empty, "Texture2D favorites are non-ScriptableObjects and must be skipped without loading.");
                Assert.That(resolverCalls, Is.EqualTo(beforeColdGet), "GetFavoritedGuids must not load non-ScriptableObject assets.");
            }
            finally
            {
                freshIntegration.Dispose();
            }
        }

        [Test]
        public void DataToolkitBridge_HonorsTypedNavigatorRejection_AndPropagatesExitGui()
        {
            string tempState = Path.Combine(_tempDir, "dt_bridge_state.json");

            var outAsset = ScriptableObject.CreateInstance<BridgeOutOfScopeManageableData>();
            string outPath = _outsideRoot + "/Excluded.asset";
            AssetDatabase.CreateAsset(outAsset, outPath);
            AssetDatabase.SaveAssetIfDirty(outAsset);

            string inOnlyPrefix = "ZGS_BridgeScope_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var restrictedSettings = new DataToolkitProjectSettings(
                projectId: "BridgeScopeTest",
                windowTitle: "Bridge Scope Test",
                menuPath: "Window/BridgeScopeTest",
                editorPrefsPrefix: inOnlyPrefix,
                searchRoots: new[] { _assetRoot },
                excludedPaths: Array.Empty<string>());
            var restrictedProfile = new DataToolkitProjectProfile(restrictedSettings);

            var prevTypedField = typeof(DataToolkitBridge).GetField("_typedNavigator",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var prevTyped = (Func<Object, ZeroEngine.EditorUI.IEditorWorkspaceRouteNavigator, bool>)prevTypedField.GetValue(null);

            try
            {
                using (var session = new DataToolkitWorkspaceSession(
                           restrictedProfile,
                           DataToolkitHostKind.Standalone,
                           new DataToolkitUserStateStore(tempState)))
                {
                    DataToolkitBridge.RegisterTypedNavigator((asset, _) =>
                    {
                        string p = AssetDatabase.GetAssetPath(asset);
                        string g = AssetDatabase.AssetPathToGUID(p);
                        var status = session.TryApplyRouteWithStatus(DataToolkitNavigation.FormatAssetRoute(g, asset.GetType()));
                        return status == DataToolkitNavigationStatus.Resolved || status == DataToolkitNavigationStatus.Accepted;
                    });

                    bool opened = DataToolkitBridge.TryOpenInDataToolkit(outAsset, null);
                    Assert.That(opened, Is.False, "Explicit Failed status from typed navigator must NOT fall back to legacy reflection.");
                    Assert.That(session.SelectedAsset, Is.Null);
                }

                // R3-09: Wrapped ExitGUIException from typed navigator must propagate rather than returning false!
                DataToolkitBridge.RegisterTypedNavigator((_, _) =>
                    throw new System.Reflection.TargetInvocationException(new ExitGUIException()));
                Assert.Throws<ExitGUIException>(() => DataToolkitBridge.TryOpenInDataToolkit(outAsset, null));
            }
            finally
            {
                DataToolkitBridge.RegisterTypedNavigator(prevTyped);
                foreach (var suffix in new[] { "SelectedType", "SelectedAssetGuid", "SelectedAssetPath", "TypeSearch", "AssetSearch", "TypeScrollX", "TypeScrollY", "AssetScrollX", "AssetScrollY", "InspectorScrollX", "InspectorScrollY", "BodyScrollX" })
                    EditorPrefs.DeleteKey(inOnlyPrefix + "_" + suffix);
            }
        }

        private static Texture2D CreateTestTexture(string folder, string name)
        {
            var tex = new Texture2D(2, 2) { name = name };
            string path = folder + "/" + name + ".asset";
            AssetDatabase.CreateAsset(tex, path);
            AssetDatabase.SaveAssetIfDirty(tex);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }
    }
}
