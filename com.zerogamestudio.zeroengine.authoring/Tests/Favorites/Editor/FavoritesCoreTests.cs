using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Favorites.Editor.Tests
{
    [TestFixture]
    public sealed class FavoritesCoreTests
    {
        private static readonly DateTime Now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        private string _tempDirectory;
        private string _assetFolder;
        private string _storagePath;
        private string _historyPath;

        [Test]
        public void FavoritesEntrypoints_KeepWindowAndShortcutIndependentOfRootAliases()
        {
            var quick = typeof(FavoritesQuickPopup).GetMethod(nameof(FavoritesQuickPopup.Open));
            var window = typeof(FavoritesWindow).GetMethod(nameof(FavoritesWindow.Open), Type.EmptyTypes);
            Assert.That(quick.IsDefined(typeof(UnityEditor.ShortcutManagement.ShortcutAttribute), false), Is.True);
            var paths = new[] { window, quick }.SelectMany(method => method.GetCustomAttributes(typeof(MenuItem), false))
                .Cast<MenuItem>().Select(menu => menu.menuItem).ToArray();
            Assert.That(paths, Does.Contain("Window/ZeroEngine/Favorites"));
#if ZEROENGINE_FAVORITES_ZGS_MENU_ALIASES
            Assert.That(paths.Count(path => path.StartsWith("ZGS/", StringComparison.Ordinal)), Is.EqualTo(2));
#else
            Assert.That(paths.Any(path => path.StartsWith("ZGS/", StringComparison.Ordinal)), Is.False);
#endif
        }

        [SetUp]
        public void SetUp()
        {
            _assetFolder = null;
            _tempDirectory = Path.Combine(Path.GetTempPath(), "ZeFavorites_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDirectory);
            _storagePath = Path.Combine(_tempDirectory, "Favorites.json");
            _historyPath = Path.Combine(_tempDirectory, "FavoritesPrefabHistory.json");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                if (!string.IsNullOrEmpty(_assetFolder) && AssetDatabase.IsValidFolder(_assetFolder))
                    Assert.That(AssetDatabase.DeleteAsset(_assetFolder), Is.True);
            }
            finally
            {
                if (Directory.Exists(_tempDirectory))
                    Directory.Delete(_tempDirectory, true);
            }
        }

        private string AssetFolder
        {
            get
            {
                if (_assetFolder == null)
                {
                    string guid = AssetDatabase.CreateFolder("Assets", "ZeFavorites_" + Guid.NewGuid().ToString("N"));
                    Assert.That(guid, Is.Not.Null.And.Not.Empty);
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    Assert.That(path, Does.StartWith("Assets/ZeFavorites_"));
                    _assetFolder = path;
                }
                return _assetFolder;
            }
        }

        private Texture2D CreateTexture(string name)
        {
            string path = AssetFolder + "/" + name + ".asset";
            var texture = new Texture2D(2, 2) { name = name };
            AssetDatabase.CreateAsset(texture, path);
            Assert.That(AssetDatabase.Contains(texture), Is.True);
            return texture;
        }

        private string CreatePrefab(string name)
        {
            string path = AssetFolder + "/" + name + ".prefab";
            var root = new GameObject(name);
            try
            {
                Assert.That(PrefabUtility.SaveAsPrefabAsset(root, path), Is.Not.Null);
                return path;
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private void WriteDocument(FavoritesDocument document)
        {
            File.WriteAllText(_storagePath, JsonUtility.ToJson(document));
        }

        [Test]
        public void AddingByObjectAndPath_MergesMembershipWithoutDuplicatingOrChangingMetadata()
        {
            var store = new FavoritesStore(_storagePath);
            var first = store.CreateGroup("美术");
            var second = store.CreateGroup("调试");
            var texture = CreateTexture("Icon");
            var entry = store.AddObject(texture, first.id);
            store.SetAlias(entry.id, "头像");
            int changes = 0;
            store.Changed += () => changes++;

            Assert.That(store.AddPath(AssetDatabase.GetAssetPath(texture), second.id), Is.SameAs(entry));
            Assert.That(store.AddObject(texture, second.id), Is.SameAs(entry));
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(store.Entries, Has.Count.EqualTo(1));
            Assert.That(entry.alias, Is.EqualTo("头像"));
            Assert.That(entry.groupIds, Is.EqualTo(new[] { first.id, second.id }));
            Assert.That(store.GetGroupNamesForEntry(entry), Is.EqualTo(new[] { "美术", "调试" }));
            Assert.That(store.IsAssetFavorited(entry.guid), Is.True);
            Assert.That(store.IsPathFavorited(entry.lastKnownPath), Is.True);

            Assert.That(store.RemoveEntryFromGroup(entry.id, first.id), Is.True);
            Assert.That(store.GetEntriesInGroup(first.id), Is.Empty);
            Assert.That(store.GetEntriesInGroup(second.id), Is.EqualTo(new[] { entry }));
            Assert.That(store.DeleteGroup(second.id), Is.True);
            store.Reload();
            Assert.That(store.GetEntriesInGroup(null).Single().id, Is.EqualTo(entry.id));
            Assert.That(store.GetEntry(entry.id).groupIds, Is.Empty);
        }

        [Test]
        public void DeleteExclusiveEntries_RemovesOnlyEntriesThatLoseTheirLastGroup()
        {
            var store = new FavoritesStore(_storagePath);
            var a = store.CreateGroup("A");
            var b = store.CreateGroup("B");
            var shared = store.AddObject(CreateTexture("Shared"), a.id);
            var exclusive = store.AddObject(CreateTexture("Exclusive"), a.id);
            var ungrouped = store.AddObject(CreateTexture("Ungrouped"));
            Assert.That(store.AddEntryToGroup(shared.id, b.id), Is.True);

            Assert.That(store.DeleteGroup(a.id, true), Is.True);
            store.Reload();
            Assert.That(store.GetEntry(exclusive.id), Is.Null);
            Assert.That(store.GetEntriesInGroup(b.id).Single().id, Is.EqualTo(shared.id));
            Assert.That(store.GetEntriesInGroup("").Single().id, Is.EqualTo(ungrouped.id));
        }

        [Test]
        public void MoveEntry_ValidatesDestinationBeforeRemovingAndPreservesUnrelatedGroups()
        {
            var store = new FavoritesStore(_storagePath);
            var a = store.CreateGroup("A");
            var b = store.CreateGroup("B");
            var c = store.CreateGroup("C");
            var entry = store.AddObject(CreateTexture("Shared"), a.id);
            store.AddEntryToGroup(entry.id, b.id);

            Assert.That(store.MoveEntryToGroup(entry.id, a.id, "unknown"), Is.False);
            Assert.That(entry.groupIds, Is.EqualTo(new[] { a.id, b.id }));
            Assert.That(store.MoveEntryToGroup(entry.id, a.id, c.id), Is.True);
            Assert.That(entry.groupIds, Is.EqualTo(new[] { b.id, c.id }));
            Assert.That(store.MoveEntryToGroup(entry.id, c.id, b.id), Is.True);
            Assert.That(entry.groupIds, Is.EqualTo(new[] { b.id }));
            Assert.That(store.MoveEntryToGroup(entry.id, null, null), Is.True);
            Assert.That(store.GetEntriesInGroup(null), Is.EqualTo(new[] { entry }));
            Assert.That(store.MoveEntryToGroup(entry.id, null, ""), Is.False);
        }

        [Test]
        public void Save_ReplacesAtomicallyWithPreviousBytesAsBackupAndRoundTripsAllFields()
        {
            var store = new FavoritesStore(_storagePath);
            Assert.That(File.Exists(_storagePath), Is.False);
            var a = store.CreateGroup("First");
            Assert.That(File.Exists(_storagePath + ".bak"), Is.False);
            var b = store.CreateGroup("Second", FavoriteColorTag.Violet);
            Assert.That(store.RenameGroup(a.id, "收藏"), Is.True);
            Assert.That(store.SetGroupColor(a.id, FavoriteColorTag.Blue), Is.True);
            Assert.That(store.MoveGroup(b.id, 0), Is.True);
            store.SetAllGroupsCollapsed(true);
            Assert.That(store.SetGroupCollapsed(a.id, false), Is.True);

            var entry = store.AddObject(CreateTexture("Snow"), b.id);
            Assert.That(store.SetEntryColor(entry.id, FavoriteColorTag.Sage), Is.True);
            Assert.That(store.SetAlias(entry.id, "雪"), Is.True);
            byte[] previous = File.ReadAllBytes(_storagePath);
            Assert.That(store.SetNote(entry.id, "第一行\n第二行"), Is.True);
            Assert.That(File.ReadAllBytes(_storagePath + ".bak"), Is.EqualTo(previous));
            Assert.That(File.ReadAllBytes(_storagePath)[0], Is.EqualTo((byte)'{'));
            Assert.That(Directory.GetFiles(_tempDirectory, "*.tmp"), Is.Empty);

            var reloaded = new FavoritesStore(_storagePath);
            Assert.That(reloaded.Health.CanWrite, Is.True);
            Assert.That(reloaded.Groups.Select(group => group.id), Is.EqualTo(new[] { b.id, a.id }));
            Assert.That(reloaded.Groups[0].collapsed, Is.True);
            Assert.That(reloaded.Entries.Single().note, Is.EqualTo("第一行\n第二行"));
            var document = new FavoritesDocument
            {
                groups = reloaded.Groups.ToList(),
                entries = reloaded.Entries.ToList()
            };
            Assert.That(JsonUtility.ToJson(document, true), Is.EqualTo(File.ReadAllText(_storagePath)));
            Assert.That(reloaded.SetAlias(entry.id, "雪"), Is.False);
            Assert.That(File.ReadAllBytes(_storagePath + ".bak"), Is.EqualTo(previous));
        }

        [Test]
        public void Reload_SortsByOrderThenTimestampAndTreatsOrphanMembershipAsUngrouped()
        {
            WriteDocument(new FavoritesDocument
            {
                groups =
                {
                    new FavoriteGroup { id = "b", order = 1, createdUtcTicks = 30 },
                    new FavoriteGroup { id = "a", order = 1, createdUtcTicks = 20 },
                    new FavoriteGroup { id = "first", order = 0, createdUtcTicks = 40 }
                },
                entries =
                {
                    new FavoriteEntry { id = "b", order = 2, addedUtcTicks = 30 },
                    new FavoriteEntry { id = "a", order = 2, addedUtcTicks = 20, groupIds = { "gone" } },
                    new FavoriteEntry { id = "first", order = 0, addedUtcTicks = 40, groupIds = { "a" } }
                }
            });

            var store = new FavoritesStore(_storagePath);
            var ordered = new[] { "first", "a", "b" };
            Assert.That(store.Groups.Select(group => group.id), Is.EqualTo(ordered));
            Assert.That(store.Entries.Select(entry => entry.id), Is.EqualTo(ordered));
            Assert.That(store.GetEntriesInGroup(null).Select(entry => entry.id), Is.EqualTo(new[] { "a", "b" }));
            Assert.That(store.GetGroupNamesForEntry(store.GetEntry("a")), Is.Empty);
        }

        [Test]
        public void FailedReplacement_RollsBackMutationAndRemovesStagingFile()
        {
            var store = new FavoritesStore(_storagePath);
            Assert.That(store.Health.CanWrite, Is.True);
            Directory.CreateDirectory(_storagePath);
            int changes = 0;
            int refreshes = 0;
            store.Changed += () => changes++;
            store.StateRefreshed += () => refreshes++;
            Assert.That(store.CreateGroup("未写入"), Is.Null);
            Assert.That(store.Groups, Is.Empty);
            Assert.That(changes, Is.Zero);
            Assert.That(refreshes, Is.EqualTo(1));
            Assert.That(store.Health.CanWrite, Is.False);
            Assert.That(store.Health.CanReset, Is.False);
            Assert.That(Directory.GetFiles(_tempDirectory, "*.tmp"), Is.Empty);
            Assert.That(Directory.Exists(_storagePath), Is.True);
        }

        [TestCase("  \t\n")]
        [TestCase("null")]
        [TestCase("[1,2]")]
        [TestCase("{}")]
        [TestCase("{\"foreignData\":true}")]
        [TestCase("{invalid json}")]
        [TestCase("{\"schemaVersion\":1,\"groups\":[")]
        public void CorruptDocument_RejectsChangesAndPreservesOriginalBytes(string badJson)
        {
            File.WriteAllText(_storagePath, badJson);
            byte[] bytes = File.ReadAllBytes(_storagePath);
            var store = new FavoritesStore(_storagePath);
            Assert.That(store.Health.CanWrite, Is.False);
            Assert.That(store.Health.HasWarning, Is.True);
            Assert.That(store.Health.LoadedFromBackup, Is.False);
            Assert.That(store.CreateGroup("拒绝"), Is.Null);
            Assert.That(store.RemoveMissingEntries(), Is.Zero);
            Assert.That(store.TryImportGroupJson("{}", out _, out _, out _), Is.False);
            store.Reload();
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(bytes));
            Assert.That(File.Exists(_storagePath + ".bak"), Is.False);
        }

        [Test]
        public void CorruptDocument_ReadsBackupWithoutWritingUntilExplicitResetArchivesOriginal()
        {
            var store = new FavoritesStore(_storagePath);
            var group = store.CreateGroup("保留");
            store.RenameGroup(group.id, "第二次保存");
            byte[] backup = File.ReadAllBytes(_storagePath + ".bak");
            byte[] bad = { 0xff, 0x12, 0x41, 0x42 };
            File.WriteAllBytes(_storagePath, bad);
            store.Reload();
            Assert.That(store.Health.LoadedFromBackup, Is.True);
            Assert.That(store.Health.CanWrite, Is.False);
            Assert.That(store.Groups.Single().name, Is.EqualTo("保留"));
            Assert.That(store.RenameGroup(group.id, "覆盖"), Is.False);
            Assert.That(store.DeleteGroup(group.id), Is.False);
            store.SetAllGroupsCollapsed(true);
            Assert.That(store.Groups.Single().collapsed, Is.False);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(bad));

            Assert.That(store.ResetCorruptedStorage(), Is.True);
            string archived = Directory.GetFiles(_tempDirectory, "*.corrupt-*.json").Single();
            Assert.That(File.ReadAllBytes(archived), Is.EqualTo(bad));
            Assert.That(File.ReadAllBytes(_storagePath + ".bak"), Is.EqualTo(backup));
            store.Reload();
            Assert.That(store.Health.CanWrite, Is.True);
            Assert.That(store.Health.HasWarning, Is.False);
            Assert.That(store.Groups, Is.Empty);
            Assert.That(store.ResetCorruptedStorage(), Is.False);
            Assert.That(store.CreateGroup("新组"), Is.Not.Null);
        }

        [Test]
        public void FutureDocument_NeverLoadsOlderBackupOrPermitsReset()
        {
            File.WriteAllText(_storagePath + ".bak", JsonUtility.ToJson(new FavoritesDocument()));
            File.WriteAllText(_storagePath, "{\"schemaVersion\":42,\"unknown\":\"newer data\"}");
            byte[] bytes = File.ReadAllBytes(_storagePath);
            var store = new FavoritesStore(_storagePath);
            Assert.That(store.Health.CanWrite, Is.False);
            Assert.That(store.Health.HasWarning, Is.True);
            Assert.That(store.Health.LoadedFromBackup, Is.False);
            Assert.That(store.CreateGroup("拒绝"), Is.Null);
            Assert.That(store.ResetCorruptedStorage(), Is.False);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(bytes));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StaleStore_CannotOverwriteANewerDocumentOnSaveOrReset(bool resetting)
        {
            if (resetting)
                File.WriteAllText(_storagePath, "broken");
            else
                WriteDocument(new FavoritesDocument());
            var store = new FavoritesStore(_storagePath);
            Assert.That(store.Health.CanWrite, Is.EqualTo(!resetting));

            WriteDocument(new FavoritesDocument { schemaVersion = 2 });
            byte[] upgraded = File.ReadAllBytes(_storagePath);
            if (resetting)
                Assert.That(store.ResetCorruptedStorage(), Is.False);
            else
                Assert.That(store.CreateGroup("过期写入"), Is.Null);
            Assert.That(store.Health.CanWrite, Is.False);
            Assert.That(store.ResetCorruptedStorage(), Is.False);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(upgraded));
            Assert.That(Directory.GetFiles(_tempDirectory, "*.tmp"), Is.Empty);
        }

        [Test]
        public void MissingGuid_IsPreservedEvenWhenItsOldPathIsOccupiedUntilExplicitRemoval()
        {
            var unrelated = CreateTexture("Replacement");
            string path = AssetDatabase.GetAssetPath(unrelated);
            var missing = new FavoriteEntry
            {
                id = "missing",
                guid = Guid.NewGuid().ToString("N"),
                localFileId = 9_000_000_001L,
                lastKnownPath = path,
                lastKnownName = "Original",
                assetTypeName = "Material",
                kind = FavoriteAssetKind.Material
            };
            WriteDocument(new FavoritesDocument { entries = { missing } });
            var store = new FavoritesStore(_storagePath);
            Assert.That(store.IsPathFavorited(path), Is.False);
            var other = store.AddObject(unrelated);
            store.Reload();
            var saved = store.GetEntry(missing.id);
            Assert.That(saved.localFileId, Is.EqualTo(missing.localFileId));
            Assert.That(saved.lastKnownPath, Is.EqualTo(path));

            var resolved = AssetIdentityUtility.Resolve(saved);
            Assert.That(resolved.Status, Is.EqualTo(FavoriteItemStatus.Missing));
            Assert.That(resolved.Asset, Is.Null);
            Assert.That(resolved.CurrentPath, Is.EqualTo(path));
            Assert.That(resolved.OriginalName, Is.EqualTo("Original"));
            Assert.That(resolved.TypeLabel, Is.EqualTo("Material"));
            Assert.That(resolved.Kind, Is.EqualTo(FavoriteAssetKind.Material));
            Assert.That(AssetIdentityUtility.GetPrimaryActionLabel(resolved), Is.EqualTo("暂不可用"));
            Assert.That(AssetIdentityUtility.ExecutePrimaryAction(resolved), Is.False);
            Assert.That(AssetIdentityUtility.PingAsset(resolved), Is.False);

            Assert.That(store.RemoveMissingEntries(), Is.EqualTo(1));
            store.Reload();
            Assert.That(store.Entries.Single().id, Is.EqualTo(other.id));
            Assert.That(store.RemoveMissingEntries(), Is.Zero);
        }

        [Test]
        public void MoveAsset_UsesCurrentPathAndNameWithoutMutatingStoredSnapshot()
        {
            var store = new FavoritesStore(_storagePath);
            var texture = CreateTexture("Before");
            var entry = store.AddObject(texture);
            string oldPath = entry.lastKnownPath;
            string newPath = AssetFolder + "/After.asset";
            Assert.That(AssetDatabase.MoveAsset(oldPath, newPath), Is.Empty);
            var moved = AssetDatabase.LoadMainAssetAtPath(newPath);

            var resolved = AssetIdentityUtility.Resolve(entry);
            Assert.That(resolved.Status, Is.EqualTo(FavoriteItemStatus.Available));
            Assert.That(resolved.Asset, Is.EqualTo(moved));
            Assert.That(resolved.CurrentPath, Is.EqualTo(newPath));
            Assert.That(resolved.OriginalName, Is.EqualTo(moved.name));
            Assert.That(resolved.TypeLabel, Is.EqualTo(nameof(Texture2D)));
            Assert.That(resolved.Kind, Is.EqualTo(FavoriteAssetKind.Texture));
            Assert.That(entry.lastKnownPath, Is.EqualTo(oldPath));
            Assert.That(store.AddPath(newPath), Is.SameAs(entry));
            Assert.That(store.IsPathFavorited(newPath), Is.True);
        }

        [Test]
        public void SubAsset_RequiresExactLongIdentifierAndNeverFallsBackToMainOrSibling()
        {
            var main = CreateTexture("Collection");
            string path = AssetDatabase.GetAssetPath(main);
            var child = new Texture2D(1, 1) { name = "Child" };
            AssetDatabase.AddObjectToAsset(child, main);
            AssetDatabase.SetMainObject(main, path);
            EditorUtility.SetDirty(main);
            AssetDatabase.SaveAssetIfDirty(main);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var mainAsset = AssetDatabase.LoadMainAssetAtPath(path);
            var subAsset = AssetDatabase.LoadAllAssetsAtPath(path).Single(asset => AssetDatabase.IsSubAsset(asset));

            var store = new FavoritesStore(_storagePath);
            var subEntry = store.AddObject(subAsset);
            Assert.That(store.IsPathFavorited(path), Is.False);
            var mainEntry = store.AddPath(path);
            Assert.That(mainEntry.guid, Is.EqualTo(subEntry.guid));
            Assert.That(mainEntry.localFileId, Is.Not.EqualTo(subEntry.localFileId));
            Assert.That(store.Entries, Has.Count.EqualTo(2));
            Assert.That(store.FindEntryByIdentity(subEntry.guid, subEntry.localFileId), Is.SameAs(subEntry));
            Assert.That(AssetIdentityUtility.Resolve(subEntry).Asset, Is.EqualTo(subAsset));
            Assert.That(AssetIdentityUtility.Resolve(mainEntry).Asset, Is.EqualTo(mainAsset));
            Assert.That(AssetIdentityUtility.TryResolveAsset(mainEntry.guid, 0, out _, out var fallback,
                out bool missing), Is.True);
            Assert.That(fallback, Is.EqualTo(mainAsset));
            Assert.That(missing, Is.False);

            var absent = new FavoriteEntry
            {
                guid = subEntry.guid,
                localFileId = long.MaxValue,
                lastKnownName = "Removed",
                lastKnownPath = "Assets/Previous.asset",
                kind = FavoriteAssetKind.Texture
            };
            Assert.That(AssetIdentityUtility.TryResolveAsset(absent.guid, absent.localFileId, out var current,
                out var asset, out missing), Is.False);
            Assert.That(current, Is.EqualTo(path));
            Assert.That(missing, Is.True);
            Assert.That(asset, Is.Null);
            var resolved = AssetIdentityUtility.Resolve(absent);
            Assert.That(resolved.Status, Is.EqualTo(FavoriteItemStatus.SubAssetMissing));
            Assert.That(resolved.CurrentPath, Is.EqualTo(absent.lastKnownPath));
            Assert.That(resolved.OriginalName, Is.EqualTo(absent.lastKnownName));
        }

        [Test]
        public void Capture_NormalizesFolderToZeroIdentifierAndRejectsSceneObjects()
        {
            var store = new FavoritesStore(_storagePath);
            var folder = store.AddPath(AssetFolder.Replace('/', '\\') + "\\");
            Assert.That(folder.kind, Is.EqualTo(FavoriteAssetKind.Folder));
            Assert.That(folder.localFileId, Is.Zero);
            Assert.That(folder.lastKnownPath, Is.EqualTo(AssetFolder));
            var resolved = AssetIdentityUtility.Resolve(folder);
            Assert.That(resolved.Asset, Is.InstanceOf<DefaultAsset>());
            Assert.That(store.AddObject(resolved.Asset), Is.SameAs(folder));
            Assert.That(AssetIdentityUtility.GetPrimaryActionLabel(resolved), Is.EqualTo("定位"));

            var sceneObject = new GameObject("NotPersistent");
            try
            {
                Assert.That(store.AddObject(sceneObject), Is.Null);
                Assert.That(store.AddObject(null), Is.Null);
                Assert.That(store.AddPath(null), Is.Null);
                Assert.That(store.Entries.Count, Is.EqualTo(1));
            }
            finally
            {
                Object.DestroyImmediate(sceneObject);
            }
        }

        [Test]
        public void Rebind_RefusesDuplicateIdentityAndPreservesEntryMetadata()
        {
            var store = new FavoritesStore(_storagePath);
            var group = store.CreateGroup("A");
            var entry = store.AddObject(CreateTexture("Original"), group.id);
            var occupied = CreateTexture("Occupied");
            var other = store.AddObject(occupied);
            var replacement = CreateTexture("New");
            store.SetAlias(entry.id, "别名");
            store.SetNote(entry.id, "备注");
            string previousGuid = entry.guid;
            Assert.That(store.RebindEntry(entry.id, occupied), Is.False);
            Assert.That(entry.guid, Is.EqualTo(previousGuid));
            Assert.That(store.RebindEntry(entry.id, replacement), Is.True);
            Assert.That(store.RemoveEntry(other.id), Is.True);

            store.Reload();
            var saved = store.GetEntry(entry.id);
            Assert.That(AssetIdentityUtility.Resolve(saved).Asset, Is.EqualTo(replacement));
            Assert.That(saved.alias, Is.EqualTo("别名"));
            Assert.That(saved.note, Is.EqualTo("备注"));
            Assert.That(saved.groupIds, Is.EqualTo(new[] { group.id }));
            Assert.That(store.IsAssetFavorited(previousGuid), Is.False);
            Assert.That(store.Entries.Count, Is.EqualTo(1));
        }

        [Test]
        public void Transfer_CreatesFreshGroupAndMergesByIdentityWithoutLeakingMemberships()
        {
            var source = new FavoritesStore(_storagePath);
            var group = source.CreateGroup("共享", FavoriteColorTag.Amber);
            source.SetGroupCollapsed(group.id, true);
            var privateGroup = source.CreateGroup("本地");
            var texture = CreateTexture("Existing");
            var existing = source.AddObject(texture, group.id);
            source.SetAlias(existing.id, "来自导出");
            var incoming = source.AddObject(CreateTexture("Incoming"), group.id);
            source.AddEntryToGroup(incoming.id, privateGroup.id);
            source.SetNote(incoming.id, "导入备注");
            source.SetEntryColor(incoming.id, FavoriteColorTag.Rose);
            string json = source.ExportGroupJson(group.id);

            var target = new FavoritesStore(Path.Combine(_tempDirectory, "Imported.json"));
            var localGroup = target.CreateGroup("已有");
            var local = target.AddObject(texture, localGroup.id);
            target.SetAlias(local.id, "保留本地");
            int changes = 0;
            target.Changed += () => changes++;
            Assert.That(target.TryImportGroupJson(json, out var imported, out int count, out string error),
                Is.True, error);
            Assert.That(count, Is.EqualTo(2));
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(imported.id, Is.Not.EqualTo(group.id));
            Assert.That(imported.name, Is.EqualTo(group.name));
            Assert.That(imported.color, Is.EqualTo(group.color));
            Assert.That(imported.collapsed, Is.True);
            target.Reload();
            Assert.That(target.Entries, Has.Count.EqualTo(2));
            Assert.That(target.GetEntriesInGroup(imported.id), Has.Count.EqualTo(2));
            Assert.That(target.GetEntry(local.id).alias, Is.EqualTo("保留本地"));
            Assert.That(target.GetEntry(local.id).groupIds, Is.EqualTo(new[] { localGroup.id, imported.id }));
            var copy = target.FindEntryByIdentity(incoming.guid, incoming.localFileId);
            Assert.That(copy.id, Is.Not.EqualTo(incoming.id));
            Assert.That(copy.groupIds, Is.EqualTo(new[] { imported.id }));
            Assert.That(copy.note, Is.EqualTo("导入备注"));
            Assert.That(copy.color, Is.EqualTo(FavoriteColorTag.Rose));
        }

        [Test]
        public void Transfer_InvalidPayloadCreatesNeitherGroupNorPartialEntries()
        {
            var store = new FavoritesStore(_storagePath);
            var transfer = new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "Rejected" },
                entries = { new FavoriteEntry { guid = Guid.NewGuid().ToString("N") }, new FavoriteEntry() }
            };
            Assert.That(store.TryImportGroupJson(JsonUtility.ToJson(transfer), out var group, out int count,
                out string error), Is.False);
            Assert.That(error, Is.Not.Empty);
            Assert.That(group, Is.Null);
            Assert.That(count, Is.Zero);
            Assert.That(store.Groups, Is.Empty);
            Assert.That(store.Entries, Is.Empty);
            Assert.That(File.Exists(_storagePath), Is.False);
        }

        [Test]
        public void Query_EveryTokenMustMatchSomeFieldCaseInsensitivelyAndKindMustMatch()
        {
            var entry = new FavoriteEntry
            {
                alias = "Hero",
                lastKnownPath = "Assets/Old/Icon.asset",
                assetTypeName = "LegacyType",
                note = "夏日活动"
            };
            var resolved = new ResolvedFavoriteAsset(entry, FavoriteItemStatus.Available,
                "Assets/Art/Blue.asset", CreateTexture("Wave"), "Wave", "Texture2D", FavoriteAssetKind.Texture);
            string[] groups = { "Draft", "Effects" };
            const string query = "  HERO\twave  art\nOlD texture legacy 夏日 eff ";

            Assert.That(AssetIdentityUtility.MatchesQuery(entry, resolved, query, FavoriteAssetKind.Texture, groups),
                Is.True);
            Assert.That(AssetIdentityUtility.MatchesQuery(entry, resolved, query, null), Is.False);
            Assert.That(AssetIdentityUtility.MatchesQuery(entry, resolved, query + "absent", null, groups), Is.False);
            Assert.That(AssetIdentityUtility.MatchesQuery(entry, resolved, query, FavoriteAssetKind.Scene, groups),
                Is.False);
            Assert.That(AssetIdentityUtility.MatchesQuery(entry, resolved, " \t ", null), Is.True);
        }

        [TestCase(-10, "刚刚")]
        [TestCase(59, "刚刚")]
        [TestCase(60, "1 分钟前")]
        [TestCase(3599, "59 分钟前")]
        [TestCase(3600, "1 小时前")]
        [TestCase(86400, "昨天")]
        [TestCase(259200, "3 天前")]
        [TestCase(604800, "2026-06-08")]
        public void RelativeTime_UsesFixedUtcClock(int ageSeconds, string expected)
        {
            Assert.That(AssetIdentityUtility.FormatRelativeTime(Now.AddSeconds(-ageSeconds).Ticks, Now),
                Is.EqualTo(expected));
        }

        [Test]
        public void ClassificationAndLabels_CoverAllKindsAndSkipDataToolkitForNonDataAssets()
        {
            var labels = Enum.GetValues(typeof(FavoriteAssetKind)).Cast<FavoriteAssetKind>()
                .Select(AssetIdentityUtility.GetKindDisplayLabel);
            Assert.That(labels, Is.EqualTo(new[] { "资产", "Prefab", "配置", "场景", "材质", "文件夹", "脚本", "音频", "贴图" }));
            Assert.That(AssetIdentityUtility.ClassifyAsset(null, "Assets/A.UNITY"), Is.EqualTo(FavoriteAssetKind.Scene));
            Assert.That(AssetIdentityUtility.ClassifyAsset(null, "Assets/B.cs"), Is.EqualTo(FavoriteAssetKind.Script));
            var store = new FavoritesStore(_storagePath);
            var prefab = AssetIdentityUtility.Resolve(store.AddPath(CreatePrefab("View")));
            Assert.That(prefab.Kind, Is.EqualTo(FavoriteAssetKind.Prefab));
            Assert.That(AssetIdentityUtility.GetPrimaryActionLabel(prefab), Is.EqualTo("编辑"));
            var texture = CreateTexture("Ordinary");
            Assert.That(DataToolkitBridge.CanOpenInDataToolkit(null), Is.False);
            Assert.That(DataToolkitBridge.CanOpenInDataToolkit(texture), Is.False);
            Assert.That(DataToolkitBridge.TryOpenInDataToolkit(texture), Is.False);
            Assert.That(AssetIdentityUtility.GetPrimaryActionLabel(AssetIdentityUtility.Resolve(store.AddObject(texture))),
                Is.EqualTo("选中"));
        }

        [Test]
        public void PrefabHistory_RevisitMovesToFrontAndCapEvictsOldestWithoutPruningMissingAssets()
        {
            string a = CreatePrefab("A");
            string b = CreatePrefab("B");
            string c = CreatePrefab("C");
            var history = new PrefabHistoryStore(_historyPath, 2);
            Assert.That(history.Record(a, Now), Is.True);
            string guid = history.Entries[0].guid;
            Assert.That(history.Record(b, Now.AddMinutes(1)), Is.True);
            Assert.That(history.Record(a, Now.AddMinutes(2)), Is.True);
            Assert.That(history.Entries.Select(entry => entry.lastKnownName), Is.EqualTo(new[] { "A", "B" }));
            Assert.That(history.Entries[0].lastOpenedUtcTicks, Is.EqualTo(Now.AddMinutes(2).Ticks));
            Assert.That(history.Record(c, Now.AddMinutes(3)), Is.True);
            Assert.That(File.Exists(_historyPath + ".bak"), Is.True);
            Assert.That(AssetDatabase.DeleteAsset(a), Is.True);

            history.Reload();
            Assert.That(history.Entries.Select(entry => entry.lastKnownPath), Is.EqualTo(new[] { c, a }));
            Assert.That(history.Entries[1].guid, Is.EqualTo(guid));
            Assert.That(history.Remove(guid), Is.True);
            Assert.That(history.Remove(guid), Is.False);
            Assert.That(history.Entries.Single().lastKnownPath, Is.EqualTo(c));
            history.Clear();
            Assert.That(new PrefabHistoryStore(_historyPath).Entries, Is.Empty);
        }

        [Test]
        public void PrefabHistory_DisabledOrInvalidPathsDoNotRecordAndChangingCapPersistsTrim()
        {
            var history = new PrefabHistoryStore(_historyPath);
            Assert.That(history.MaxEntries, Is.EqualTo(30));
            var a = CreatePrefab("A");
            var b = CreatePrefab("B");
            history.Enabled = false;
            Assert.That(history.Record(a), Is.False);
            history.Enabled = true;
            Assert.That(history.Record(AssetFolder + "/Gone.prefab"), Is.False);
            Assert.That(history.Record(AssetDatabase.GetAssetPath(CreateTexture("NotPrefab"))), Is.False);
            Assert.That(File.Exists(_historyPath), Is.False);
            int changes = 0;
            history.Changed += () => changes++;
            Assert.That(history.Record(a), Is.True);
            Assert.That(history.Record(b), Is.True);
            history.MaxEntries = 1;
            Assert.That(changes, Is.EqualTo(3));
            Assert.That(new PrefabHistoryStore(_historyPath).Entries.Single().lastKnownPath, Is.EqualTo(b));
        }

        [TestCase("null")]
        [TestCase("{\"schemaVersion\":2,\"entries\":[]}")]
        public void PrefabHistory_InvalidOrFutureDocumentCannotBeOverwritten(string json)
        {
            File.WriteAllText(_historyPath, json);
            var history = new PrefabHistoryStore(_historyPath);
            Assert.That(history.Record(CreatePrefab("Unrecorded")), Is.False);
            history.Clear();
            Assert.That(File.ReadAllText(_historyPath), Is.EqualTo(json));
        }

        [Test]
        public void FindMainEntryByGuid_MatchesRealMainPrefabAndLegacyZeroWithoutMatchingSubAssets()
        {
            var store = new FavoritesStore(_storagePath);

            // 1. Real Prefab captured via AddObject (verify actual non-zero localFileId).
            string prefabPath = CreatePrefab("HeroPrefab");
            var prefabObj = AssetDatabase.LoadMainAssetAtPath(prefabPath);
            var prefabEntry = store.AddObject(prefabObj);
            Assert.That(prefabEntry, Is.Not.Null);
            Assert.That(prefabEntry.localFileId, Is.Not.Zero);
            Assert.That(store.FindMainEntryByGuid(prefabEntry.guid), Is.SameAs(prefabEntry));
            Assert.That(store.IsAssetFavorited(prefabEntry.guid, 0), Is.True);
            Assert.That(store.RemoveEntry(store.FindMainEntryByGuid(prefabEntry.guid).id), Is.True);
            Assert.That(store.FindMainEntryByGuid(prefabEntry.guid), Is.Null);
            Assert.That(store.IsAssetFavorited(prefabEntry.guid, 0), Is.False);

            // 2. Sub-asset isolation: only sub-asset favorited must NOT match FindMainEntryByGuid.
            var main = CreateTexture("BundleMain");
            string bundlePath = AssetDatabase.GetAssetPath(main);
            var child = new Texture2D(1, 1) { name = "BundleSub" };
            AssetDatabase.AddObjectToAsset(child, main);
            AssetDatabase.SetMainObject(main, bundlePath);
            EditorUtility.SetDirty(main);
            AssetDatabase.SaveAssetIfDirty(main);
            AssetDatabase.ImportAsset(bundlePath, ImportAssetOptions.ForceSynchronousImport);
            var subAsset = AssetDatabase.LoadAllAssetsAtPath(bundlePath).Single(asset => AssetDatabase.IsSubAsset(asset));

            var subEntry = store.AddObject(subAsset);
            Assert.That(store.FindMainEntryByGuid(subEntry.guid), Is.Null);
            Assert.That(store.IsAssetFavorited(subEntry.guid, 0), Is.False);
            Assert.That(store.IsPathFavorited(bundlePath), Is.False);

            // Adding the main asset alongside the sub-asset returns only the main entry.
            var mainEntry = store.AddPath(bundlePath);
            Assert.That(store.FindMainEntryByGuid(subEntry.guid), Is.SameAs(mainEntry));
            Assert.That(store.FindMainEntryByGuid(subEntry.guid), Is.Not.SameAs(subEntry));

            // 3. Legacy zero localFileId record resolves AND is reused on re-add without creating duplicates.
            var legacyTex = CreateTexture("LegacyZero");
            string legacyPath = AssetDatabase.GetAssetPath(legacyTex);
            Assert.That(AssetIdentityUtility.TryCaptureFromObject(legacyTex, out string legacyGuid, out long realLocalId,
                out _, out _, out _, out _), Is.True);
            Assert.That(realLocalId, Is.Not.Zero);

            var legacySub = new Texture2D(1, 1) { name = "LegacySub" };
            AssetDatabase.AddObjectToAsset(legacySub, legacyTex);
            AssetDatabase.SetMainObject(legacyTex, legacyPath);
            EditorUtility.SetDirty(legacyTex);
            AssetDatabase.SaveAssetIfDirty(legacyTex);
            AssetDatabase.ImportAsset(legacyPath, ImportAssetOptions.ForceSynchronousImport);
            var loadedLegacyMain = AssetDatabase.LoadMainAssetAtPath(legacyPath);
            var loadedLegacySub = AssetDatabase.LoadAllAssetsAtPath(legacyPath).Single(AssetDatabase.IsSubAsset);

            var legacyStore = new FavoritesStore(Path.Combine(_tempDirectory, "Legacy.json"));
            File.WriteAllText(legacyStore.StoragePath, JsonUtility.ToJson(new FavoritesDocument
            {
                entries =
                {
                    new FavoriteEntry
                    {
                        id = "legacy-zero",
                        guid = legacyGuid,
                        localFileId = 0,
                        alias = "旧别名",
                        note = "旧备注",
                        lastKnownPath = legacyPath,
                        lastKnownName = "LegacyZero",
                        kind = FavoriteAssetKind.Texture
                    }
                }
            }));
            legacyStore.Reload();
            var grp = legacyStore.CreateGroup("G");

            Assert.That(legacyStore.FindMainEntryByGuid(legacyGuid)?.id, Is.EqualTo("legacy-zero"));
            Assert.That(legacyStore.IsAssetFavorited(legacyGuid, 0), Is.True);
            Assert.That(legacyStore.IsPathFavorited(legacyPath), Is.True);

            // Single & batch re-add of main asset must reuse legacy-zero (never create duplicate).
            Assert.That(legacyStore.AddPath(legacyPath)?.id, Is.EqualTo("legacy-zero"));
            Assert.That(legacyStore.AddObject(loadedLegacyMain)?.id, Is.EqualTo("legacy-zero"));
            var batchNoOp = legacyStore.AddPaths(new[] { legacyPath });
            Assert.That(batchNoOp.Saved, Is.True);
            Assert.That(batchNoOp.AddedCount, Is.Zero);
            Assert.That(batchNoOp.ExistingCount, Is.EqualTo(1));
            var batchGroup = legacyStore.AddObjects(new[] { loadedLegacyMain, loadedLegacyMain }, grp.id);
            Assert.That(batchGroup.Saved, Is.True);
            Assert.That(batchGroup.AddedCount, Is.Zero);
            Assert.That(batchGroup.UpdatedCount, Is.EqualTo(1));
            Assert.That(batchGroup.ExistingCount, Is.EqualTo(1));
            Assert.That(legacyStore.Entries, Has.Count.EqualTo(1));
            Assert.That(legacyStore.GetEntry("legacy-zero").alias, Is.EqualTo("旧别名"));
            Assert.That(legacyStore.GetEntry("legacy-zero").groupIds, Is.EqualTo(new[] { grp.id }));

            // Coexisting sub-asset must still be added distinctly and never collide with legacy-zero.
            var addedLegacySub = legacyStore.AddObject(loadedLegacySub);
            Assert.That(addedLegacySub, Is.Not.Null);
            Assert.That(addedLegacySub.id, Is.Not.EqualTo("legacy-zero"));
            Assert.That(legacyStore.Entries, Has.Count.EqualTo(2));

            // Single remove clears main asset completely while preserving sub-asset.
            Assert.That(legacyStore.RemoveEntry(legacyStore.FindMainEntryByGuid(legacyGuid).id), Is.True);
            Assert.That(legacyStore.FindMainEntryByGuid(legacyGuid), Is.Null);
            Assert.That(legacyStore.IsAssetFavorited(legacyGuid, 0), Is.False);
            Assert.That(legacyStore.Entries.Single().id, Is.EqualTo(addedLegacySub.id));
        }

        [Test]
        public void StoreHealth_CanResetOnlyWhenCorruptedAndNeverForFutureSchemaReadLockOrWriteFailure()
        {
            var healthy = new FavoritesStore(_storagePath);
            Assert.That(healthy.Health.CanWrite, Is.True);
            Assert.That(healthy.Health.CanReset, Is.False);

            // Locked healthy file (FileShare.None) -> ReadError, NOT Corrupt, CanReset MUST be false.
            var group = healthy.CreateGroup("KeepMe");
            Assert.That(group, Is.Not.Null);
            byte[] healthyBytes = File.ReadAllBytes(_storagePath);
            using (var exclusiveLock = new FileStream(_storagePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var lockedStore = new FavoritesStore(_storagePath);
                Assert.That(lockedStore.Health.CanWrite, Is.False);
                Assert.That(lockedStore.Health.HasWarning, Is.True);
                Assert.That(lockedStore.Health.CanReset, Is.False);
                Assert.That(lockedStore.ResetCorruptedStorage(), Is.False);
                Assert.That(lockedStore.CreateGroup("Blocked"), Is.Null);
            }
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(healthyBytes));
            var afterUnlock = new FavoritesStore(_storagePath);
            Assert.That(afterUnlock.Health.CanWrite, Is.True);
            Assert.That(afterUnlock.Health.CanReset, Is.False);
            Assert.That(afterUnlock.Health.HasWarning, Is.False);
            Assert.That(afterUnlock.Groups.Single().name, Is.EqualTo("KeepMe"));

            // Future schema -> CanReset must be false.
            File.WriteAllText(_storagePath, "{\"schemaVersion\":99}");
            var future = new FavoritesStore(_storagePath);
            Assert.That(future.Health.CanWrite, Is.False);
            Assert.That(future.Health.HasWarning, Is.True);
            Assert.That(future.Health.CanReset, Is.False);
            Assert.That(future.ResetCorruptedStorage(), Is.False);

            // Corrupted JSON -> CanReset must be true, and resets to false after successful reset.
            File.WriteAllText(_storagePath, "{broken");
            var corrupt = new FavoritesStore(_storagePath);
            Assert.That(corrupt.Health.CanWrite, Is.False);
            Assert.That(corrupt.Health.HasWarning, Is.True);
            Assert.That(corrupt.Health.CanReset, Is.True);
            Assert.That(corrupt.ResetCorruptedStorage(), Is.True);
            Assert.That(corrupt.Health.CanWrite, Is.True);
            Assert.That(corrupt.Health.CanReset, Is.False);

            // Blocked write path (directory at storagePath) -> ReadError, CanWrite == false, CanReset == false.
            string dirBlockedPath = Path.Combine(_tempDirectory, "BlockedDir");
            Directory.CreateDirectory(dirBlockedPath);
            var blocked = new FavoritesStore(dirBlockedPath);
            Assert.That(blocked.Health.CanWrite, Is.False);
            Assert.That(blocked.Health.CanReset, Is.False);
            Assert.That(blocked.CreateGroup("Fail"), Is.Null);
            Assert.That(blocked.Health.CanReset, Is.False);

            // Same lockedStore instance recovers cleanly via Reload() once exclusive lock is released.
            string lockReloadPath = Path.Combine(_tempDirectory, "LockReload.json");
            var seedStore = new FavoritesStore(lockReloadPath);
            seedStore.CreateGroup("BeforeLock");
            byte[] lockBytes = File.ReadAllBytes(lockReloadPath);
            FavoritesStore lockedInstance;
            using (new FileStream(lockReloadPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedInstance = new FavoritesStore(lockReloadPath);
                Assert.That(lockedInstance.Health.CanWrite, Is.False);
                Assert.That(lockedInstance.Health.CanReset, Is.False);
                Assert.That(lockedInstance.CreateGroup("WhileLocked"), Is.Null);
            }
            Assert.That(File.ReadAllBytes(lockReloadPath), Is.EqualTo(lockBytes));
            lockedInstance.Reload();
            Assert.That(lockedInstance.Health.CanWrite, Is.True);
            Assert.That(lockedInstance.Health.HasWarning, Is.False);
            Assert.That(lockedInstance.Groups.Single().name, Is.EqualTo("BeforeLock"));
            Assert.That(lockedInstance.CreateGroup("AfterUnlock"), Is.Not.Null);
        }

        [Test]
        public void BatchAddObjectsAndPaths_CommitsOnceAtomicallyAndRollsBackOnExceptionsOrConflicts()
        {
            var store = new FavoritesStore(_storagePath);
            var group = store.CreateGroup("BatchGroup");
            var t1 = CreateTexture("BatchA");
            var t2 = CreateTexture("BatchB");
            var t3 = CreateTexture("BatchC");
            var t4 = CreateTexture("BatchD");
            var sceneObj = new GameObject("TransientSceneObj");
            try
            {
                byte[] beforeFirstBatch = File.ReadAllBytes(_storagePath);
                int changes = 0;
                store.Changed += () => changes++;

                // 1. Single batch with duplicates + invalid objects -> 1 atomic replace (.bak == beforeFirstBatch), 1 Changed.
                var first = store.AddObjects(new Object[] { t1, t2, t1, null, sceneObj }, group.id);
                Assert.That(first.Saved, Is.True);
                Assert.That(first.AddedCount, Is.EqualTo(2));
                Assert.That(first.UpdatedCount, Is.EqualTo(0));
                Assert.That(first.ExistingCount, Is.EqualTo(1));
                Assert.That(first.RejectedCount, Is.EqualTo(2));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(File.ReadAllBytes(_storagePath + ".bak"), Is.EqualTo(beforeFirstBatch));

                var reloaded = new FavoritesStore(_storagePath);
                Assert.That(reloaded.GetEntriesInGroup(group.id), Has.Count.EqualTo(2));

                // 2. Enumeration exception midway must leave ZERO mutations in memory or on subsequent unrelated saves.
                var secondGroup = store.CreateGroup("SecondBatch");
                changes = 0;
                IEnumerable<Object> ThrowingBatch()
                {
                    yield return t1; // existing entry being added to secondGroup
                    yield return t3; // brand new entry
                    throw new InvalidOperationException("Simulated enumeration failure");
                }
                Assert.Throws<InvalidOperationException>(() => store.AddObjects(ThrowingBatch(), secondGroup.id));
                Assert.That(changes, Is.Zero);
                Assert.That(store.Entries, Has.Count.EqualTo(2));
                Assert.That(store.GetEntriesInGroup(secondGroup.id), Is.Empty);
                // Perform an unrelated save and reload to prove zero residue leaked into disk.
                Assert.That(store.CreateGroup("Unrelated"), Is.Not.Null);
                var afterUnrelated = new FavoritesStore(_storagePath);
                Assert.That(afterUnrelated.Entries, Has.Count.EqualTo(2));
                Assert.That(afterUnrelated.GetEntriesInGroup(secondGroup.id), Is.Empty);

                // 3. Batch AddPaths adds t3 and adds existing t1 to secondGroup in 1 replace.
                byte[] beforePathsBatch = File.ReadAllBytes(_storagePath);
                changes = 0;
                var byPaths = store.AddPaths(new[]
                {
                    AssetDatabase.GetAssetPath(t1),
                    AssetDatabase.GetAssetPath(t3),
                    "Assets/DoesNotExist/Missing.asset"
                }, secondGroup.id);
                Assert.That(byPaths.Saved, Is.True);
                Assert.That(byPaths.AddedCount, Is.EqualTo(1));
                Assert.That(byPaths.UpdatedCount, Is.EqualTo(1));
                Assert.That(byPaths.RejectedCount, Is.EqualTo(1));
                Assert.That(changes, Is.EqualTo(1));
                Assert.That(File.ReadAllBytes(_storagePath + ".bak"), Is.EqualTo(beforePathsBatch));

                // 4. Same-version external replacement removing target group -> StateRefreshed fires,
                //    stale groupId retry is rejected and NEVER leaks into ungrouped!
                int refreshes = 0;
                store.StateRefreshed += () => refreshes++;
                WriteDocument(new FavoritesDocument()); // valid v1 without 'group'
                changes = 0;
                var conflict = store.AddObjects(new Object[] { t4 }, group.id);
                Assert.That(conflict.Saved, Is.False);
                Assert.That(changes, Is.Zero);
                Assert.That(refreshes, Is.EqualTo(1));
                Assert.That(store.GetGroup(group.id), Is.Null);
                Assert.That(store.Entries, Is.Empty);

                // Retrying with the deleted explicit groupId must fail cleanly instead of adding ungrouped.
                var retryDeletedGroup = store.AddObjects(new Object[] { t4 }, group.id);
                Assert.That(retryDeletedGroup.Saved, Is.False);
                Assert.That(store.Entries, Is.Empty);
                Assert.That(store.AddObject(t4, group.id), Is.Null);
                Assert.That(store.Entries, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(sceneObj);
            }
        }

        [Test]
        public void CreateGroupWithObjects_CommitsAtomicallyInSingleSaveAndLeavesNoOrphanOnFailure()
        {
            var store = new FavoritesStore(_storagePath);
            var existingGroup = store.CreateGroup("Base");
            var t1 = CreateTexture("Atomic1");
            var t2 = CreateTexture("Atomic2");
            var t3 = CreateTexture("Atomic3");
            store.AddObject(t1, existingGroup.id);

            byte[] beforeAtomic = File.ReadAllBytes(_storagePath);
            int changes = 0;
            store.Changed += () => changes++;

            var result = store.CreateGroupWithObjects("Combo", FavoriteColorTag.Amber, new Object[] { t1, t2, t2, null }, out var created);
            Assert.That(result.Saved, Is.True);
            Assert.That(created, Is.Not.Null);
            Assert.That(result.AddedCount, Is.EqualTo(1));
            Assert.That(result.UpdatedCount, Is.EqualTo(1));
            Assert.That(result.ExistingCount, Is.EqualTo(1));
            Assert.That(result.RejectedCount, Is.EqualTo(1));
            Assert.That(changes, Is.EqualTo(1));
            Assert.That(File.ReadAllBytes(_storagePath + ".bak"), Is.EqualTo(beforeAtomic));

            var reloaded = new FavoritesStore(_storagePath);
            Assert.That(reloaded.GetGroup(created.id)?.name, Is.EqualTo("Combo"));
            Assert.That(reloaded.GetEntriesInGroup(created.id), Has.Count.EqualTo(2));

            // Failure on disk write must roll back BOTH the new group and entries (zero orphan group).
            WriteDocument(new FavoritesDocument { schemaVersion = 2 });
            byte[] upgraded = File.ReadAllBytes(_storagePath);
            changes = 0;
            var failed = store.CreateGroupWithObjects("Orphan", FavoriteColorTag.Rose, new Object[] { t3 }, out var failedGroup);
            Assert.That(failed.Saved, Is.False);
            Assert.That(failedGroup, Is.Null);
            Assert.That(changes, Is.Zero);
            Assert.That(store.Groups, Is.Empty);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(upgraded));

            // Empty / all-rejected / throwing enumeration must NOT create empty orphan groups.
            string cleanPath = Path.Combine(_tempDirectory, "CreateGroupGuard.json");
            var guardStore = new FavoritesStore(cleanPath);
            var sceneObj = new GameObject("RejectMe");
            try
            {
                var emptyRes = guardStore.CreateGroupWithObjects("EmptyGroup", FavoriteColorTag.Blue, Array.Empty<Object>(), out var g1);
                Assert.That(emptyRes.Saved, Is.False);
                Assert.That(g1, Is.Null);
                var rejectedRes = guardStore.CreateGroupWithObjects("BadOnly", FavoriteColorTag.Blue, new Object[] { null, sceneObj }, out var g2);
                Assert.That(rejectedRes.Saved, Is.False);
                Assert.That(rejectedRes.RejectedCount, Is.EqualTo(2));
                Assert.That(g2, Is.Null);

                IEnumerable<Object> ThrowDuringCreate()
                {
                    yield return t3;
                    throw new InvalidOperationException("Boom");
                }
                Assert.Throws<InvalidOperationException>(() =>
                    guardStore.CreateGroupWithObjects("Thrown", FavoriteColorTag.Blue, ThrowDuringCreate(), out _));
                Assert.That(guardStore.Groups, Is.Empty);
                Assert.That(guardStore.Entries, Is.Empty);
                Assert.That(File.Exists(cleanPath), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(sceneObj);
            }
        }

        [Test]
        public void AtomicMetadataAndGroupUpdate_ConflictNeverOverwritesOtherWritersChanges()
        {
            var storeA = new FavoritesStore(_storagePath);
            var grp = storeA.CreateGroup("OldGroup", FavoriteColorTag.Slate);
            var entry = storeA.AddObject(CreateTexture("ConflictTex"), grp.id);
            Assert.That(storeA.UpdateEntryMetadata(entry.id, "OldAlias", "old-note", FavoriteColorTag.Slate), Is.True);

            var storeB = new FavoritesStore(_storagePath);
            Assert.That(storeB.UpdateEntryMetadata(entry.id, "OldAlias", "writerB-note", FavoriteColorTag.Amber), Is.True);
            byte[] bytesAfterB = File.ReadAllBytes(_storagePath);

            int changesA = 0;
            int refreshesA = 0;
            storeA.Changed += () => changesA++;
            storeA.StateRefreshed += () => refreshesA++;

            // Single atomic UpdateEntryMetadata fails on conflict and preserves Writer B's bytes verbatim.
            Assert.That(storeA.UpdateEntryMetadata(entry.id, "NewAliasA", "old-note", FavoriteColorTag.Slate), Is.False);
            Assert.That(changesA, Is.Zero);
            Assert.That(refreshesA, Is.EqualTo(1));
            Assert.That(storeA.Health.HasWarning, Is.True);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(bytesAfterB));
            Assert.That(storeA.GetEntry(entry.id).note, Is.EqualTo("writerB-note"));

            // Same atomic conflict protection for UpdateGroup.
            var storeC = new FavoritesStore(_storagePath);
            Assert.That(storeB.UpdateGroup(grp.id, "GroupFromB", FavoriteColorTag.Rose), Is.True);
            byte[] bytesAfterGroupB = File.ReadAllBytes(_storagePath);
            Assert.That(storeC.UpdateGroup(grp.id, "GroupFromC", FavoriteColorTag.Violet), Is.False);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(bytesAfterGroupB));
            Assert.That(storeC.GetGroup(grp.id).name, Is.EqualTo("GroupFromB"));
        }

        [Test]
        public void RebindAndImport_PreserveLegacyZeroIdUniquenessBidirectionallyWithoutMergingSubAssets()
        {
            var main = CreateTexture("BidirectionalMain");
            string path = AssetDatabase.GetAssetPath(main);
            var sub = new Texture2D(1, 1) { name = "BidirectionalSub" };
            AssetDatabase.AddObjectToAsset(sub, main);
            AssetDatabase.SetMainObject(main, path);
            EditorUtility.SetDirty(main);
            AssetDatabase.SaveAssetIfDirty(main);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var loadedMain = AssetDatabase.LoadMainAssetAtPath(path);
            var loadedSub = AssetDatabase.LoadAllAssetsAtPath(path).Single(AssetDatabase.IsSubAsset);

            Assert.That(AssetIdentityUtility.TryCaptureFromObject(loadedMain, out string guid, out long realMainId,
                out _, out _, out _, out _), Is.True);
            Assert.That(realMainId, Is.Not.Zero);

            // Local store has legacy (guid, 0) record + another entry to rebind.
            var otherTex = CreateTexture("OtherEntry");
            var localStore = new FavoritesStore(_storagePath);
            File.WriteAllText(_storagePath, JsonUtility.ToJson(new FavoritesDocument
            {
                entries =
                {
                    new FavoriteEntry
                    {
                        id = "legacy-main",
                        guid = guid,
                        localFileId = 0,
                        alias = "本地旧别名",
                        note = "本地旧备注",
                        color = FavoriteColorTag.Rose,
                        lastKnownPath = path,
                        lastKnownName = "BidirectionalMain",
                        kind = FavoriteAssetKind.Texture
                    }
                }
            }));
            localStore.Reload();
            var otherEntry = localStore.AddObject(otherTex);

            // IsAssetFavorited with real non-zero mainLocalId matches legacy zero-ID record consistently.
            Assert.That(localStore.IsAssetFavorited(guid, realMainId), Is.True);

            // Rebind otherEntry onto loadedMain must be REJECTED (already owned by legacy-main).
            Assert.That(localStore.RebindEntry(otherEntry.id, loadedMain), Is.False);
            Assert.That(localStore.Entries, Has.Count.EqualTo(2));

            // Importing a group containing real (guid, realMainId) + sub-asset must merge main into legacy-main
            // while keeping sub-asset separate.
            var exportStore = new FavoritesStore(Path.Combine(_tempDirectory, "ExportReal.json"));
            var expGroup = exportStore.CreateGroup("FromReal");
            exportStore.AddObject(loadedMain, expGroup.id);
            exportStore.AddObject(loadedSub, expGroup.id);
            string jsonReal = exportStore.ExportGroupJson(expGroup.id);

            Assert.That(localStore.TryImportGroupJson(jsonReal, out var imported1, out int importedCount1, out string err1), Is.True, err1);
            Assert.That(importedCount1, Is.EqualTo(2));
            Assert.That(localStore.Entries, Has.Count.EqualTo(3)); // legacy-main + otherEntry + sub-asset (NO duplicate main!)
            Assert.That(localStore.GetEntry("legacy-main").alias, Is.EqualTo("本地旧别名"));
            Assert.That(localStore.GetEntry("legacy-main").note, Is.EqualTo("本地旧备注"));
            Assert.That(localStore.GetEntry("legacy-main").color, Is.EqualTo(FavoriteColorTag.Rose));
            Assert.That(localStore.GetEntry("legacy-main").groupIds, Contains.Item(imported1.id));

            // Reverse direction: store has real (guid, realMainId), importing legacy (guid, 0) merges without duplicate.
            var reverseStore = new FavoritesStore(Path.Combine(_tempDirectory, "ReverseReal.json"));
            var revMain = reverseStore.AddObject(loadedMain);
            reverseStore.SetAlias(revMain.id, "真实主资产");
            string jsonLegacy = JsonUtility.ToJson(new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "FromLegacy" },
                entries =
                {
                    new FavoriteEntry
                    {
                        id = "old-zero",
                        guid = guid,
                        localFileId = 0,
                        lastKnownPath = path,
                        lastKnownName = "BidirectionalMain",
                        kind = FavoriteAssetKind.Texture
                    }
                }
            });
            Assert.That(reverseStore.TryImportGroupJson(jsonLegacy, out var imported2, out int importedCount2, out string err2), Is.True, err2);
            Assert.That(importedCount2, Is.EqualTo(1));
            Assert.That(reverseStore.Entries, Has.Count.EqualTo(1));
            Assert.That(reverseStore.GetEntry(revMain.id).alias, Is.EqualTo("真实主资产"));
            Assert.That(reverseStore.GetEntry(revMain.id).groupIds, Contains.Item(imported2.id));
        }

        [Test]
        public void ReentrantBatchEnumeration_RejectsStalePlanWithoutUngroupedLeakOrFakeCounts()
        {
            var store = new FavoritesStore(_storagePath);
            var group = store.CreateGroup("TargetG");
            var existingTex = CreateTexture("ReentrantExisting");
            var newTex = CreateTexture("ReentrantNew");
            store.AddObject(existingTex);

            // Case 1: Enumerator deletes target group mid-iteration -> rejected cleanly, no ungrouped leak.
            IEnumerable<Object> DeleteGroupDuringEnum()
            {
                yield return newTex;
                store.DeleteGroup(group.id);
            }
            var res1 = store.AddObjects(DeleteGroupDuringEnum(), group.id);
            Assert.That(res1.Saved, Is.False);
            Assert.That(res1.EffectiveCount, Is.Zero);
            var reloaded1 = new FavoritesStore(_storagePath);
            Assert.That(reloaded1.Entries, Has.Count.EqualTo(1)); // only existingTex

            // Case 2: Enumerator triggers Reload() mid-iteration -> rejected cleanly, UpdatedCount == 0.
            var group2 = store.CreateGroup("TargetG2");
            IEnumerable<Object> ReloadDuringEnum()
            {
                yield return existingTex;
                store.Reload();
            }
            var res2 = store.AddObjects(ReloadDuringEnum(), group2.id);
            Assert.That(res2.Saved, Is.False);
            Assert.That(res2.UpdatedCount, Is.Zero);
            Assert.That(store.GetEntriesInGroup(group2.id), Is.Empty);
        }

        [Test]
        public void DuplicateOrEmptyIds_RejectedAsCorruptProtectionToPreventWrongDeletion()
        {
            WriteDocument(new FavoritesDocument
            {
                entries =
                {
                    new FavoriteEntry { id = "dup", guid = Guid.NewGuid().ToString("N"), lastKnownName = "First" },
                    new FavoriteEntry { id = "dup", guid = Guid.NewGuid().ToString("N"), lastKnownName = "Second" }
                }
            });
            byte[] originalBytes = File.ReadAllBytes(_storagePath);
            var dupStore = new FavoritesStore(_storagePath);
            Assert.That(dupStore.Health.CanWrite, Is.False);
            Assert.That(dupStore.Health.CanReset, Is.True);
            Assert.That(dupStore.RemoveEntry("dup"), Is.False);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(originalBytes));

            WriteDocument(new FavoritesDocument
            {
                groups = { new FavoriteGroup { id = "", name = "NoId" } }
            });
            var emptyIdStore = new FavoritesStore(_storagePath);
            Assert.That(emptyIdStore.Health.CanWrite, Is.False);
            Assert.That(emptyIdStore.Health.CanReset, Is.True);
        }

        [Test]
        public void ConcurrentWriters_MutexBlocksSecondWriterAndSerializesWithoutLostUpdates()
        {
            var seed = new FavoritesStore(_storagePath);
            Assert.That(seed.CreateGroup("Seed"), Is.Not.Null);
            byte[] baselineBytes = File.ReadAllBytes(_storagePath);

            // 1. Deterministic mutex contention proof: keep holding path mutex until worker's TryWrite
            //    hits the 2s MutexAcquireTimeout and fails cleanly. Removing Mutex from TryWrite makes this FAIL.
            var heldWriter = new FavoritesStore(_storagePath);
            using (var holdMutex = FavoritesStorage.CreatePathMutex(_storagePath))
            {
                Assert.That(holdMutex.WaitOne(TimeSpan.FromSeconds(5)), Is.True);
                Task<bool> blockedWrite;
                try
                {
                    blockedWrite = Task.Run(() => heldWriter.CreateGroup("BlockedByMutex") != null);
                    Assert.That(blockedWrite.Wait(TimeSpan.FromSeconds(10)), Is.True,
                        "Blocked writer task did not complete within bounded wait.");
                }
                finally
                {
                    holdMutex.ReleaseMutex();
                }

                Assert.That(blockedWrite.Result, Is.False,
                    "Writer succeeded while another thread held the storage path mutex.");
                Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(baselineBytes));
                Assert.That(heldWriter.Groups.Select(g => g.name), Does.Not.Contain("BlockedByMutex"));
            }

            // Once mutex is released, Reload + write succeeds cleanly.
            heldWriter.Reload();
            Assert.That(heldWriter.CreateGroup("AfterMutexReleased"), Is.Not.Null);

            // 2. Bounded two-writer concurrent race iterations (two independent stores).
            for (int iteration = 0; iteration < 5; iteration++)
            {
                var writerA = new FavoritesStore(_storagePath);
                var writerB = new FavoritesStore(_storagePath);
                using var barrier = new Barrier(2);

                var taskA = Task.Run(() =>
                {
                    Assert.That(barrier.SignalAndWait(TimeSpan.FromSeconds(5)), Is.True);
                    return writerA.CreateGroup("FromA_" + iteration) != null;
                });
                var taskB = Task.Run(() =>
                {
                    Assert.That(barrier.SignalAndWait(TimeSpan.FromSeconds(5)), Is.True);
                    return writerB.CreateGroup("FromB_" + iteration) != null;
                });

                Assert.That(Task.WaitAll(new Task[] { taskA, taskB }, TimeSpan.FromSeconds(10)), Is.True,
                    $"Iteration {iteration}: concurrent writer tasks timed out.");
                Assert.That(taskA.Result ^ taskB.Result, Is.True,
                    $"Iteration {iteration}: expected strictly one concurrent writer to succeed (A={taskA.Result}, B={taskB.Result})");
            }

            var finalStore = new FavoritesStore(_storagePath);
            Assert.That(finalStore.Health.CanWrite, Is.True);
            Assert.That(finalStore.Groups, Has.Count.EqualTo(7)); // Seed + AfterMutexReleased + 5 winners
        }

        [Test]
        public void SharedInstanceConcurrentUpdates_PreserveBothConfirmedWritesOnReload()
        {
            var store = new FavoritesStore(_storagePath);
            var grp = store.CreateGroup("SharedG", FavoriteColorTag.Slate);
            var entry = store.AddObject(CreateTexture("SharedInstanceTex"), grp.id);

            for (int i = 0; i < 6; i++)
            {
                string expectedAlias = "Alias_" + i;
                string expectedGroup = "Group_" + i;
                using var barrier = new Barrier(2);

                var taskEntry = Task.Run(() =>
                {
                    Assert.That(barrier.SignalAndWait(TimeSpan.FromSeconds(5)), Is.True);
                    return store.UpdateEntryMetadata(entry.id, expectedAlias, "note_" + i, FavoriteColorTag.Blue);
                });
                var taskGroup = Task.Run(() =>
                {
                    Assert.That(barrier.SignalAndWait(TimeSpan.FromSeconds(5)), Is.True);
                    return store.UpdateGroup(grp.id, expectedGroup, FavoriteColorTag.Amber);
                });

                Assert.That(Task.WaitAll(new Task[] { taskEntry, taskGroup }, TimeSpan.FromSeconds(10)), Is.True);
                Assert.That(taskEntry.Result, Is.True);
                Assert.That(taskGroup.Result, Is.True);

                var reloaded = new FavoritesStore(_storagePath);
                Assert.That(reloaded.GetEntry(entry.id)?.alias, Is.EqualTo(expectedAlias));
                Assert.That(reloaded.GetGroup(grp.id)?.name, Is.EqualTo(expectedGroup));
            }
        }

        [Test]
        public void OfflineImportConflictAndFolderNonZeroId_PreserveMainAssetUniqueness()
        {
            // 1. Offline zero vs non-zero conflict on same GUID is rejected bidirectionally before mutation.
            string absentGuid = Guid.NewGuid().ToString("N");
            var storeA = new FavoritesStore(_storagePath);
            WriteDocument(new FavoritesDocument
            {
                entries =
                {
                    new FavoriteEntry
                    {
                        id = "offline-zero",
                        guid = absentGuid,
                        localFileId = 0,
                        lastKnownName = "AbsentPrefab",
                        kind = FavoriteAssetKind.Prefab
                    }
                }
            });
            storeA.Reload();

            string importNonZero = JsonUtility.ToJson(new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "AmbiguousNonZero" },
                entries =
                {
                    new FavoriteEntry { id = "imp-1", guid = absentGuid, localFileId = 987654321L, lastKnownName = "AbsentPrefab" }
                }
            });
            Assert.That(storeA.TryImportGroupJson(importNonZero, out var g1, out _, out string err1), Is.False);
            Assert.That(g1, Is.Null);
            Assert.That(err1, Is.Not.Empty);
            Assert.That(storeA.Entries, Has.Count.EqualTo(1));
            Assert.That(storeA.Groups, Is.Empty);

            // Reverse: local has non-zero, offline import has zero -> rejected cleanly.
            string revPath = Path.Combine(_tempDirectory, "OfflineReverse.json");
            File.WriteAllText(revPath, JsonUtility.ToJson(new FavoritesDocument
            {
                entries =
                {
                    new FavoriteEntry { id = "offline-nonzero", guid = absentGuid, localFileId = 987654321L, lastKnownName = "AbsentPrefab" }
                }
            }));
            var storeB = new FavoritesStore(revPath);
            string importZero = JsonUtility.ToJson(new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "AmbiguousZero" },
                entries =
                {
                    new FavoriteEntry { id = "imp-2", guid = absentGuid, localFileId = 0, lastKnownName = "AbsentPrefab" }
                }
            });
            Assert.That(storeB.TryImportGroupJson(importZero, out var g2, out _, out string err2), Is.False);
            Assert.That(g2, Is.Null);
            Assert.That(err2, Is.Not.Empty);
            Assert.That(storeB.Entries, Has.Count.EqualTo(1));

            // Offline distinct non-zero sub-assets on same GUID -> no zero ambiguity, allowed.
            string importDistinctSub = JsonUtility.ToJson(new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "DistinctSub" },
                entries =
                {
                    new FavoriteEntry { id = "imp-3", guid = absentGuid, localFileId = 555555L, lastKnownName = "SubB" }
                }
            });
            Assert.That(storeB.TryImportGroupJson(importDistinctSub, out var gSub, out int subCount, out string errSub), Is.True, errSub);
            Assert.That(gSub, Is.Not.Null);
            Assert.That(subCount, Is.EqualTo(1));
            Assert.That(storeB.Entries, Has.Count.EqualTo(2));

            // 2. Folder with non-zero localFileId: TryResolve refuses raw tampered record, while Import normalizes to 0.
            string folderGuid = AssetDatabase.AssetPathToGUID(AssetFolder);
            var tamperedFolder = new FavoriteEntry
            {
                id = "bad-folder",
                guid = folderGuid,
                localFileId = 123,
                lastKnownPath = AssetFolder,
                lastKnownName = "Folder",
                kind = FavoriteAssetKind.Folder
            };
            var tamperedResolved = AssetIdentityUtility.Resolve(tamperedFolder);
            Assert.That(tamperedResolved.IsAvailable, Is.False);
            Assert.That(tamperedResolved.Status, Is.EqualTo(FavoriteItemStatus.SubAssetMissing));

            string folderStorePath = Path.Combine(_tempDirectory, "FolderImport.json");
            var folderStore = new FavoritesStore(folderStorePath);
            string importWeirdFolder = JsonUtility.ToJson(new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "FolderGrp" },
                entries = { tamperedFolder }
            });
            Assert.That(folderStore.TryImportGroupJson(importWeirdFolder, out var fGrp, out int fCount, out string fErr), Is.True, fErr);
            Assert.That(fGrp, Is.Not.Null);
            Assert.That(fCount, Is.EqualTo(1));
            Assert.That(folderStore.Entries.Single().localFileId, Is.Zero);
            Assert.That(folderStore.IsAssetFavorited(folderGuid, 0), Is.True);
            Assert.That(folderStore.IsPathFavorited(AssetFolder), Is.True);
            Assert.That(folderStore.AddPath(AssetFolder), Is.SameAs(folderStore.Entries.Single()));
            Assert.That(folderStore.Entries, Has.Count.EqualTo(1));
        }

        [Test]
        public void PrefabHistoryStore_LockedFileRecoveryTryClearConflictAndCorruptReset()
        {
            string a = CreatePrefab("HistA");
            string b = CreatePrefab("HistB");
            string c = CreatePrefab("HistC");

            var seed = new PrefabHistoryStore(_historyPath);
            Assert.That(seed.Record(a, Now), Is.True);
            Assert.That(seed.Record(b, Now.AddMinutes(1)), Is.True);
            byte[] validBytes = File.ReadAllBytes(_historyPath);

            // 1. Exclusive file lock -> ReadError (CanWrite=false, CanReset=false), same instance recovers after unlock + Reload().
            PrefabHistoryStore lockedHistory;
            using (new FileStream(_historyPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                lockedHistory = new PrefabHistoryStore(_historyPath);
                Assert.That(lockedHistory.Health.CanWrite, Is.False);
                Assert.That(lockedHistory.Health.HasWarning, Is.True);
                Assert.That(lockedHistory.Health.CanReset, Is.False);
                Assert.That(lockedHistory.ResetCorruptedStorage(), Is.False);
                Assert.That(lockedHistory.Record(c, Now.AddMinutes(2)), Is.False);
                Assert.That(lockedHistory.TryClear(), Is.False);
            }
            Assert.That(File.ReadAllBytes(_historyPath), Is.EqualTo(validBytes));
            lockedHistory.Reload();
            Assert.That(lockedHistory.Health.CanWrite, Is.True);
            Assert.That(lockedHistory.Health.HasWarning, Is.False);
            Assert.That(lockedHistory.Record(c, Now.AddMinutes(2)), Is.True);

            // 2. External v1 update before TryClear -> conflict returns false, fires StateRefreshed, preserves disk history.
            var external = new PrefabHistoryStore(_historyPath);
            Assert.That(external.Record(a, Now.AddMinutes(5)), Is.True);
            byte[] externalBytes = File.ReadAllBytes(_historyPath);
            int changes = 0;
            int refreshes = 0;
            lockedHistory.Changed += () => changes++;
            lockedHistory.StateRefreshed += () => refreshes++;
            Assert.That(lockedHistory.TryClear(), Is.False);
            Assert.That(changes, Is.Zero);
            Assert.That(refreshes, Is.EqualTo(1));
            Assert.That(File.ReadAllBytes(_historyPath), Is.EqualTo(externalBytes));

            // 3. After syncing, TryClear succeeds cleanly.
            Assert.That(lockedHistory.TryClear(), Is.True);
            Assert.That(new PrefabHistoryStore(_historyPath).Entries, Is.Empty);

            // 3b. Empty-snapshot TryClear conflict (both missing file & existing empty file):
            //     if another writer recorded an entry while A was still empty, A.TryClear MUST return false & sync.
            string emptyMissingPath = Path.Combine(_tempDirectory, "EmptyMissingHist.json");
            var emptyA = new PrefabHistoryStore(emptyMissingPath);
            var writerB = new PrefabHistoryStore(emptyMissingPath);
            Assert.That(writerB.Record(a, Now.AddMinutes(6)), Is.True);
            int emptyRefreshes = 0;
            emptyA.StateRefreshed += () => emptyRefreshes++;
            Assert.That(emptyA.TryClear(), Is.False);
            Assert.That(emptyRefreshes, Is.EqualTo(1));
            Assert.That(new PrefabHistoryStore(emptyMissingPath).Entries, Has.Count.EqualTo(1));
            Assert.That(emptyA.Entries, Has.Count.EqualTo(1));

            string emptyExistingPath = Path.Combine(_tempDirectory, "EmptyExistingHist.json");
            File.WriteAllText(emptyExistingPath, JsonUtility.ToJson(new PrefabHistoryDocument()));
            var emptyA2 = new PrefabHistoryStore(emptyExistingPath);
            var writerB2 = new PrefabHistoryStore(emptyExistingPath);
            Assert.That(writerB2.Record(b, Now.AddMinutes(7)), Is.True);
            int emptyRefreshes2 = 0;
            emptyA2.StateRefreshed += () => emptyRefreshes2++;
            Assert.That(emptyA2.TryClear(), Is.False);
            Assert.That(emptyRefreshes2, Is.EqualTo(1));
            Assert.That(new PrefabHistoryStore(emptyExistingPath).Entries, Has.Count.EqualTo(1));

            // 4. Future schema blocks ResetCorruptedStorage & TryClear; corrupt JSON allows ResetCorruptedStorage.
            File.WriteAllText(_historyPath, "{\"schemaVersion\":9,\"entries\":[]}");
            var futureHist = new PrefabHistoryStore(_historyPath);
            Assert.That(futureHist.Health.CanWrite, Is.False);
            Assert.That(futureHist.Health.CanReset, Is.False);
            Assert.That(futureHist.ResetCorruptedStorage(), Is.False);
            Assert.That(futureHist.TryClear(), Is.False);

            File.WriteAllText(_historyPath, "{corrupt");
            byte[] badHistBytes = File.ReadAllBytes(_historyPath);
            var corruptHist = new PrefabHistoryStore(_historyPath);
            Assert.That(corruptHist.Health.CanWrite, Is.False);
            Assert.That(corruptHist.Health.CanReset, Is.True);
            Assert.That(corruptHist.ResetCorruptedStorage(), Is.True);
            string archivedHist = Directory.GetFiles(_tempDirectory, "FavoritesPrefabHistory.json.corrupt-*.json").Single();
            Assert.That(File.ReadAllBytes(archivedHist), Is.EqualTo(badHistBytes));
            Assert.That(corruptHist.Health.CanWrite, Is.True);
            Assert.That(corruptHist.Record(a, Now.AddMinutes(10)), Is.True);
        }

        [Test]
        public void RejectedBatchEnumeration_DoesNotHoldInstanceLockAcrossExternalEnumerator()
        {
            var store = new FavoritesStore(_storagePath);
            var tex = CreateTexture("LockFreeEnumTex");

            IEnumerable<Object> CrossThreadReadingEnumerator()
            {
                // If _sync were held while counting rejected items, reading store.Health on another thread would deadlock.
                var probe = Task.Run(() => store.Health.CanWrite);
                Assert.That(probe.Wait(TimeSpan.FromSeconds(5)), Is.True,
                    "External enumerator deadlocked trying to read store.Health from another thread.");
                yield return tex;
            }

            var rejectedAdd = store.AddObjects(CrossThreadReadingEnumerator(), "nonexistent-group");
            Assert.That(rejectedAdd.Saved, Is.False);
            Assert.That(rejectedAdd.RejectedCount, Is.EqualTo(1));

            var rejectedCreate = store.CreateGroupWithObjects("   ", FavoriteColorTag.Blue, CrossThreadReadingEnumerator(), out var grp);
            Assert.That(rejectedCreate.Saved, Is.False);
            Assert.That(rejectedCreate.RejectedCount, Is.EqualTo(1));
            Assert.That(grp, Is.Null);
        }

        [Test]
        public void OfflineSameBatchAmbiguity_RejectedWithoutMutatingDiskOrStore()
        {
            var store = new FavoritesStore(_storagePath);
            store.CreateGroup("Existing");
            byte[] beforeBytes = File.ReadAllBytes(_storagePath);
            int changes = 0;
            store.Changed += () => changes++;

            string absentGuid = Guid.NewGuid().ToString("N");
            string ambiguousBatch = JsonUtility.ToJson(new FavoriteGroupTransferDocument
            {
                group = new FavoriteGroup { name = "BadBatch" },
                entries =
                {
                    new FavoriteEntry { id = "a", guid = absentGuid, localFileId = 0, lastKnownName = "A" },
                    new FavoriteEntry { id = "b", guid = absentGuid, localFileId = 7777L, lastKnownName = "B" }
                }
            });

            Assert.That(store.TryImportGroupJson(ambiguousBatch, out var grp, out int count, out string err), Is.False);
            Assert.That(grp, Is.Null);
            Assert.That(count, Is.Zero);
            Assert.That(err, Is.Not.Empty);
            Assert.That(changes, Is.Zero);
            Assert.That(store.Groups, Has.Count.EqualTo(1));
            Assert.That(store.Entries, Is.Empty);
            Assert.That(File.ReadAllBytes(_storagePath), Is.EqualTo(beforeBytes));
        }

        [Test]
        public void ConditionalPatch_PreservesConcurrentUntouchedFieldsAndRejectsSameFieldConflict()
        {
            var store = new FavoritesStore(_storagePath);
            var grp = store.CreateGroup("OldG", FavoriteColorTag.Slate);
            var entry = store.AddObject(CreateTexture("PatchTex"), grp.id);
            Assert.That(store.UpdateEntryMetadata(entry.id, "A", "N0", FavoriteColorTag.Slate), Is.True);

            // 1. User opens editor with (A, N0, Slate). Concurrent writer updates Note to N1.
            //    User changes only Alias to B -> TryPatchEntryMetadata merges Alias=B while keeping Note=N1!
            Assert.That(store.SetNote(entry.id, "N1"), Is.True);
            Assert.That(store.TryPatchEntryMetadata(entry.id, "A", "N0", FavoriteColorTag.Slate, "B", "N0", FavoriteColorTag.Slate), Is.True);
            var reloaded = new FavoritesStore(_storagePath);
            Assert.That(reloaded.GetEntry(entry.id).alias, Is.EqualTo("B"));
            Assert.That(reloaded.GetEntry(entry.id).note, Is.EqualTo("N1"));

            // 2. If another writer ALSO changed Alias (B -> C), patching Alias with stale expected B is rejected!
            Assert.That(store.SetAlias(entry.id, "C"), Is.True);
            Assert.That(store.TryPatchEntryMetadata(entry.id, "B", "N1", FavoriteColorTag.Slate, "D", "N1", FavoriteColorTag.Slate), Is.False);
            Assert.That(new FavoritesStore(_storagePath).GetEntry(entry.id).alias, Is.EqualTo("C"));

            // 3. Same conditional merge & conflict safety for Group: concurrent color update preserved when only renaming.
            Assert.That(store.SetGroupColor(grp.id, FavoriteColorTag.Amber), Is.True);
            Assert.That(store.TryPatchGroup(grp.id, "OldG", FavoriteColorTag.Slate, "NewG", FavoriteColorTag.Slate), Is.True);
            var reloadedGrp = new FavoritesStore(_storagePath).GetGroup(grp.id);
            Assert.That(reloadedGrp.name, Is.EqualTo("NewG"));
            Assert.That(reloadedGrp.color, Is.EqualTo(FavoriteColorTag.Amber));

            // Stale rename conflict rejected when name was changed concurrently.
            Assert.That(store.RenameGroup(grp.id, "ExternalG"), Is.True);
            Assert.That(store.TryPatchGroup(grp.id, "NewG", FavoriteColorTag.Amber, "StaleG", FavoriteColorTag.Amber), Is.False);
            Assert.That(new FavoritesStore(_storagePath).GetGroup(grp.id).name, Is.EqualTo("ExternalG"));
        }

        [Test]
        public void WindowMainThreadRefreshPump_AcceptsWorkerSignalAndResetsCleanlyOnDisable()
        {
            var win = ScriptableObject.CreateInstance<FavoritesWindow>();
            try
            {
                // Signal from a worker thread must set pending flag safely without touching Unity delayCall/UI.
                var worker = Task.Run(() => win.SimulateStoreChangedForTest());
                Assert.That(worker.Wait(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(win.HasPendingMainThreadRebuild, Is.True);

                // Main thread pump drains flag cleanly.
                win.PumpMainThreadRefreshForTest();
                Assert.That(win.HasPendingMainThreadRebuild, Is.False);

                // Subsequent worker signals continue to work (no stuck pending flag).
                var worker2 = Task.Run(() => win.SimulateStoreChangedForTest());
                Assert.That(worker2.Wait(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(win.HasPendingMainThreadRebuild, Is.True);

                // OnDisable clears pending state and ignores further worker signals.
                win.SimulateDisableForTest();
                Assert.That(win.HasPendingMainThreadRebuild, Is.False);
                var worker3 = Task.Run(() => win.SimulateStoreChangedForTest());
                Assert.That(worker3.Wait(TimeSpan.FromSeconds(5)), Is.True);
                Assert.That(win.HasPendingMainThreadRebuild, Is.False);
            }
            finally
            {
                if (win != null)
                    Object.DestroyImmediate(win);
            }
        }

        [Test]
        public void ExternalDropPayloadExtractor_MatchesActualCaptureRulesAndFallsBackToValidPaths()
        {
            var tex = CreateTexture("DropTex");
            string texPath = AssetDatabase.GetAssetPath(tex);
            var sub = new Texture2D(1, 1) { name = "DropSub" };
            AssetDatabase.AddObjectToAsset(sub, tex);
            AssetDatabase.SetMainObject(tex, texPath);
            EditorUtility.SetDirty(tex);
            AssetDatabase.SaveAssetIfDirty(tex);
            AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceSynchronousImport);
            var loadedSub = AssetDatabase.LoadAllAssetsAtPath(texPath).Single(AssetDatabase.IsSubAsset);

            var sceneObj = new GameObject("NotPersistableDrop");
            try
            {
                // 1. Uncapturable objectReferences + valid path -> falls back cleanly to validPaths.
                bool okFallback = FavoritesWindow.TryExtractExternalDropPayload(
                    new Object[] { null, sceneObj },
                    new[] { "Assets/DoesNotExist.asset", texPath },
                    out var objs1,
                    out var paths1);
                Assert.That(okFallback, Is.True);
                Assert.That(objs1, Is.Null);
                Assert.That(paths1, Is.EqualTo(new[] { texPath }));

                // 2. Valid sub-asset object reference + parent path -> keeps exact sub-asset object without duplicating main path.
                bool okSub = FavoritesWindow.TryExtractExternalDropPayload(
                    new Object[] { loadedSub },
                    new[] { texPath },
                    out var objs2,
                    out var paths2);
                Assert.That(okSub, Is.True);
                Assert.That(objs2, Is.EqualTo(new Object[] { loadedSub }));
                Assert.That(paths2, Is.Null);

                // 3. Invalid object + invalid path -> rejected (no false Copy cursor).
                bool okInvalid = FavoritesWindow.TryExtractExternalDropPayload(
                    new Object[] { sceneObj },
                    new[] { "Assets/DoesNotExist/Missing.asset" },
                    out var objs3,
                    out var paths3);
                Assert.That(okInvalid, Is.False);
                Assert.That(objs3, Is.Null);
                Assert.That(paths3, Is.Null);
            }
            finally
            {
                Object.DestroyImmediate(sceneObj);
            }
        }

        [Test]
        public void QuickPopupDragLifecycle_IgnoresUnrelatedGlobalPayloadExecutesDeferredCloseAndCleansUpOnDisable()
        {
            var tex = CreateTexture("QuickDragTex");
            var unrelated = CreateTexture("UnrelatedDragTex");
            var popup = ScriptableObject.CreateInstance<FavoritesQuickPopup>();
            int closeCalls = 0;
            popup.CloseOverrideForTest = () => closeCalls++;
            try
            {
                // 1. Unrelated global DragAndDrop payload: actually execute deferred close check -> closes immediately, never watches.
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new Object[] { unrelated };
                popup.SimulateLostFocusForTest();
                popup.RunDeferredCloseCheckForTest();
                Assert.That(closeCalls, Is.EqualTo(1));
                Assert.That(popup.IsWatchingDrag, Is.False);
                Assert.That(popup.IsDraggingOut, Is.False);

                // 2. Local drag -> lost focus -> native drag clears -> finishes session and deferred close runs.
                closeCalls = 0;
                DragAndDrop.objectReferences = new Object[] { tex };
                popup.BeginDragWatch(tex);
                Assert.That(popup.IsWatchingDrag, Is.True);
                popup.SimulateLostFocusForTest();
                Assert.That(popup.HasPendingCloseAfterDrag, Is.True);
                popup.RunDeferredCloseCheckForTest();
                Assert.That(closeCalls, Is.Zero); // still dragging -> preserved

                DragAndDrop.objectReferences = Array.Empty<Object>();
                popup.PollDragCompletionForTest(EditorApplication.timeSinceStartup + 0.2);
                Assert.That(popup.IsWatchingDrag, Is.False);
                Assert.That(popup.IsDraggingOut, Is.False);
                popup.RunDeferredCloseCheckForTest();
                Assert.That(closeCalls, Is.EqualTo(1));

                // 3. Focus return clears pending close; 30s hard cap terminates even if payload lingers.
                closeCalls = 0;
                DragAndDrop.objectReferences = new Object[] { tex };
                popup.BeginDragWatch(tex);
                popup.SimulateLostFocusForTest();
                popup.SimulateFocusForTest();
                Assert.That(popup.HasPendingCloseAfterDrag, Is.False);
                popup.PollDragCompletionForTest(EditorApplication.timeSinceStartup + 35.0);
                Assert.That(popup.IsWatchingDrag, Is.False);
                Assert.That(popup.IsDraggingOut, Is.False);

                // 4. OnDisable while actively watching clears all state and blocks queued callbacks from re-arming or closing.
                closeCalls = 0;
                DragAndDrop.objectReferences = new Object[] { tex };
                popup.BeginDragWatch(tex);
                popup.SimulateLostFocusForTest();
                Assert.That(popup.IsWatchingDrag, Is.True);
                popup.SimulateDisableForTest();
                Assert.That(popup.IsWatchingDrag, Is.False);
                Assert.That(popup.IsDraggingOut, Is.False);
                Assert.That(popup.HasPendingCloseAfterDrag, Is.False);

                popup.RunDeferredCloseCheckForTest();
                popup.PollDragCompletionForTest(EditorApplication.timeSinceStartup + 1.0);
                Assert.That(closeCalls, Is.Zero);
                Assert.That(popup.IsWatchingDrag, Is.False);
            }
            finally
            {
                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = Array.Empty<Object>();
                DragAndDrop.paths = Array.Empty<string>();
                if (popup != null)
                    Object.DestroyImmediate(popup);
            }
        }

        [AttributeUsage(AttributeTargets.Class)]
        private sealed class ManageableDataAttribute : Attribute { }

        [ManageableData]
        private sealed class TestManageableSubAsset : ScriptableObject { }

        [Test]
        public void DataToolkitBridge_RejectsSubAssetsAndNonPersistentObjects()
        {
            var inMemory = ScriptableObject.CreateInstance<TestManageableSubAsset>();
            try
            {
                Assert.That(DataToolkitBridge.CanOpenInDataToolkit(inMemory), Is.False);
                Assert.That(DataToolkitBridge.TryOpenInDataToolkit(inMemory), Is.False);

                string path = AssetFolder + "/ManagedPair.asset";
                var main = ScriptableObject.CreateInstance<TestManageableSubAsset>();
                main.name = "ManagedMain";
                AssetDatabase.CreateAsset(main, path);
                var sub = ScriptableObject.CreateInstance<TestManageableSubAsset>();
                sub.name = "ManagedSub";
                AssetDatabase.AddObjectToAsset(sub, main);
                AssetDatabase.SetMainObject(main, path);
                EditorUtility.SetDirty(main);
                AssetDatabase.SaveAssetIfDirty(main);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);

                var loadedMain = AssetDatabase.LoadMainAssetAtPath(path);
                var loadedSub = AssetDatabase.LoadAllAssetsAtPath(path).Single(AssetDatabase.IsSubAsset);
                Assert.That(AssetDatabase.IsMainAsset(loadedMain), Is.True);
                Assert.That(AssetDatabase.IsSubAsset(loadedSub), Is.True);

                bool toolkitAssemblyLoaded = AppDomain.CurrentDomain.GetAssemblies()
                    .Any(asm => asm.GetName().Name == "ZeroEngine.DataToolkit.Editor" ||
                                asm.GetType("ZGS.DataToolkit.Editor.DataToolkitWindow") != null);

                Assert.That(DataToolkitBridge.CanOpenInDataToolkit(loadedMain), Is.EqualTo(toolkitAssemblyLoaded));
                Assert.That(DataToolkitBridge.CanOpenInDataToolkit(loadedSub), Is.False);
                Assert.That(DataToolkitBridge.TryOpenInDataToolkit(loadedSub), Is.False);
            }
            finally
            {
                Object.DestroyImmediate(inMemory);
            }
        }

        [Test]
        public void FavoritesDashboardPanel_ProvidesNativePrecisionStudioVisualElementView()
        {
            var host = ScriptableObject.CreateInstance<FavoritesWindow>();
            try
            {
                using var panel = new FavoritesDashboardPanel();
                Assert.That(panel, Is.InstanceOf<ZeroEngine.EditorUI.IEditorWorkspaceVisualElementPanel>());
                var ctx = new ZeroEngine.EditorUI.EditorWorkspacePanelContext(host, "com.zerogamestudio.zeroengine.favorites", "favorites", (_, _) => false);
                panel.Activate(ctx);
                var view = panel.CreateWorkspaceView(ctx);
                Assert.That(view, Is.Not.Null);
                Assert.That(view.ClassListContains("ze-fav-shell"), Is.True);
            }
            finally
            {
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void FindMainEntryByGuid_ZeroLoadFastExitForAbsentGuidAndIsolatesSubAssets()
        {
            var store = new FavoritesStore(_storagePath);

            // Absent GUID returns null immediately without touching AssetDatabase.
            var tex = CreateTexture("ZeroLoadTex");
            string texPath = AssetDatabase.GetAssetPath(tex);
            string texGuid = AssetDatabase.AssetPathToGUID(texPath);
            Assert.That(store.FindMainEntryByGuid(texGuid), Is.Null);
            Assert.That(store.IsAssetFavorited(texGuid), Is.False);

            // Create sub-asset inside same file and favorite ONLY the sub-asset -> FindMainEntryByGuid must still return null.
            var sub = new Texture2D(1, 1) { name = "ZeroLoadSub" };
            AssetDatabase.AddObjectToAsset(sub, tex);
            AssetDatabase.SetMainObject(tex, texPath);
            EditorUtility.SetDirty(tex);
            AssetDatabase.SaveAssetIfDirty(tex);
            AssetDatabase.ImportAsset(texPath, ImportAssetOptions.ForceSynchronousImport);
            var loadedSub = AssetDatabase.LoadAllAssetsAtPath(texPath).Single(AssetDatabase.IsSubAsset);

            var subEntry = store.AddObject(loadedSub);
            Assert.That(subEntry, Is.Not.Null);
            Assert.That(store.FindMainEntryByGuid(texGuid), Is.Null, "Sub-asset favorite must never match FindMainEntryByGuid.");

            // Now favorite main asset with a custom note -> main entry resolves distinctly without colliding with sub-asset.
            var mainEntry = store.AddObject(tex);
            Assert.That(mainEntry, Is.Not.Null);
            Assert.That(store.SetNote(mainEntry.id, "MainNote"), Is.True);
            var resolvedMain = store.FindMainEntryByGuid(texGuid);
            Assert.That(resolvedMain, Is.Not.Null);
            Assert.That(resolvedMain.id, Is.EqualTo(mainEntry.id));
            Assert.That(resolvedMain.note, Is.EqualTo("MainNote"));
        }
    }
}
