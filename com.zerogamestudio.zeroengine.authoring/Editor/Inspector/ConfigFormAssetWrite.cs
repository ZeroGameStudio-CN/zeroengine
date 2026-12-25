using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal static class ConfigFormAssetWrite
    {
        internal static string FileStamp(ScriptableObject asset)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path)) throw new InvalidOperationException("找不到配置文件。");
            using var file = File.OpenRead(Path.Combine(Application.dataPath, "..", path));
            using var hash = SHA256.Create();
            return Convert.ToBase64String(hash.ComputeHash(file));
        }

        internal static string SyncExternalFile(ScriptableObject asset, string originalStamp)
        {
            if (!asset) throw new InvalidOperationException("配置资产已移除。");
            string current = FileStamp(asset);
            if (originalStamp == current) return current;
            if (EditorUtility.IsDirty(asset)) throw new InvalidOperationException($"请先处理 {asset.name} 在 Inspector 中的未保存修改。");
            string path = AssetDatabase.GetAssetPath(asset);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            if (!asset || AssetDatabase.LoadMainAssetAtPath(path) != asset)
                throw new InvalidOperationException("资产身份已变化，请重新打开工作台。");
            if (current != FileStamp(asset)) throw new InvalidOperationException("文件在重新读取时又有修改，请重新核对。");
            return current;
        }

        internal static bool Commit(string undoName, IReadOnlyList<ScriptableObject> assets, Func<bool> edit, Action verify = null) =>
            CommitWithFinalizer(undoName, assets, edit, verify, null, null);

        internal static bool CommitWithFinalizer(string undoName, IReadOnlyList<ScriptableObject> assets, Func<bool> edit,
            Action verify, Action finish, Action undoFinish)
        {
            if (assets == null || assets.Count == 0) throw new InvalidOperationException("没有可保存的配置。");
            var snapshots = assets.Distinct().Select(asset => new Snapshot(asset)).ToArray();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            try
            {
                Undo.RecordObjects(snapshots.Select(item => (UnityEngine.Object)item.Asset).ToArray(), undoName);
                if (!edit()) return false;
                Undo.SetCurrentGroupName(undoName);
                Undo.FlushUndoRecordObjects();
                verify?.Invoke();
                foreach (var item in snapshots) item.AssertDiskBaseline();
                foreach (var item in snapshots) item.Save();
                verify?.Invoke();
                finish?.Invoke();
                Undo.SetCurrentGroupName(undoName);
                Undo.CollapseUndoOperations(group);
                return true;
            }
            catch (Exception failure)
            {
                var recovery = new List<string>();
                bool protectedAsset = false;
                try
                {
                    Undo.FlushUndoRecordObjects();
                    Undo.RevertAllDownToGroup(group);
                }
                catch (Exception error) { recovery.Add(error.Message); }
                try { undoFinish?.Invoke(); }
                catch (Exception error) { recovery.Add(error.Message); }
                foreach (var item in snapshots.Reverse())
                {
                    try { item.Restore(); }
                    catch (Exception error)
                    {
                        recovery.Add(error.Message);
                        protectedAsset = true;
                        item.Protect(failure.Message + "\n" + error.Message);
                    }
                }
                if (recovery.Count != 0)
                    throw new InvalidOperationException((protectedAsset
                        ? ConfigFormWriteGuard.Heading + "\n" + ConfigFormWriteGuard.Guidance + "\n"
                        : "保存中断，请检查资产。\n") + failure.Message + "\n" + string.Join("\n", recovery), failure);
                throw;
            }
            finally { Undo.IncrementCurrentGroup(); }
        }

        private sealed class Snapshot
        {
            internal readonly ScriptableObject Asset;
            private readonly string path, absolute, originalJson, assetGuid;
            private readonly byte[] metadata;
            private readonly byte[] originalFile;
            private byte[] savedFile;
            private bool attempted;

            internal Snapshot(ScriptableObject asset)
            {
                if (!asset || !AssetDatabase.IsMainAsset(asset)) throw new InvalidOperationException("配置资产已移除。");
                ConfigFormWriteGuard.RequireWritable(asset);
                Asset = asset;
                path = AssetDatabase.GetAssetPath(asset);
                absolute = Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
                var file = new FileInfo(absolute);
                if (!file.Exists || file.IsReadOnly || !AssetDatabase.IsOpenForEdit(path))
                    throw new InvalidOperationException($"资产文件不可写：{path}");
                if (EditorUtility.IsDirty(asset))
                    throw new InvalidOperationException($"请先处理资产自身的未保存修改：{path}");
                assetGuid = AssetDatabase.AssetPathToGUID(path);
                metadata = File.ReadAllBytes(absolute + ".meta");
                originalFile = File.ReadAllBytes(absolute);
                originalJson = EditorJsonUtility.ToJson(asset);
            }

            private bool SameAsset() => Asset && AssetDatabase.GetAssetPath(Asset) == path &&
                AssetDatabase.AssetPathToGUID(path) == assetGuid && File.Exists(absolute + ".meta") &&
                File.ReadAllBytes(absolute + ".meta").SequenceEqual(metadata);

            internal void Protect(string details) => ConfigFormWriteGuard.Protect(assetGuid, path, details);

            internal void AssertDiskBaseline()
            {
                ConfigFormWriteGuard.RequireWritable(Asset);
                if (!SameAsset() || !File.Exists(absolute) ||
                    !File.ReadAllBytes(absolute).SequenceEqual(originalFile))
                    throw new InvalidOperationException($"资产文件已在其他位置修改，请重新审查：{path}");
            }

            internal void Save()
            {
                AssertDiskBaseline();
                EditorUtility.SetDirty(Asset);
                string expected = EditorJsonUtility.ToJson(Asset);
                attempted = true;
                // A thrown save or a failed first read has no trusted write receipt.
                // A later read might already contain an unrelated editor's change.
                AssetDatabase.SaveAssetIfDirty(Asset);
                savedFile = ConfigFormRecovery.ReadAfterSave(absolute);
                if (savedFile.SequenceEqual(originalFile))
                    throw new InvalidOperationException($"改动未写入资产文件：{path}");
                if (EditorUtility.IsDirty(Asset) && EditorJsonUtility.ToJson(Asset) == expected)
                    EditorUtility.ClearDirty(Asset);
            }

            internal void Restore()
            {
                if (Asset && AssetDatabase.GetAssetPath(Asset) == path && AssetDatabase.AssetPathToGUID(path) == assetGuid)
                {
                    EditorJsonUtility.FromJsonOverwrite(originalJson, Asset);
                    EditorUtility.ClearDirty(Asset);
                }
                if (!attempted || (savedFile != null && savedFile.SequenceEqual(originalFile))) return;
                ConfigFormRecovery.Restore(absolute, originalFile, savedFile, SameAsset);
            }
        }
    }
}
