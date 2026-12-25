using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    internal static class InspectorLayoutStore
    {
        internal const string AssetRoot = "Assets/ZeroEngine/Development/InspectorLayouts";
        internal const string SaveTemplateUndo = "保存配置表单模板";
        internal const string CreateTemplateUndo = "创建配置表单模板";
        internal static event Action TemplatesChanged;
        private static Dictionary<string, string[]> layoutPaths;

        static InspectorLayoutStore() => EditorApplication.projectChanged += () => layoutPaths = null;

        internal static ConfigFormLayout Load(Object target)
        {
            var script = InspectorTargets.Script(target);
            return script ? ReadTemplate(TemplatePath(script)) : null;
        }

        internal static string TemplateIdentity(ConfigFormLayout template) =>
            template ? AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(template)) : null;

        internal static ConfigFormLayout SaveTemplate(
            ConfigFormLayout draft, string baselineGuid, string baselineJson)
        {
            return SavePreparedTemplate(PrepareTemplate(draft, baselineGuid, baselineJson, null));
        }

        internal static TemplateWrite PrepareTemplate(ConfigFormLayout draft, string baselineGuid, string baselineJson, string baselineFileStamp)
        {
            if (!ConfigFormPreview.IsActive || draft.version != ConfigFormLayout.CurrentVersion || !draft.targetScript)
                throw new InvalidOperationException("请先启用共享配置并关联当前版本的模板。");

            string path = TemplatePath(draft.targetScript, true);
            var current = ReadTemplate(path);
            if (current && baselineFileStamp != null && ConfigFormAssetWrite.FileStamp(current) != baselineFileStamp)
                throw new InvalidOperationException("共享模板文件已在磁盘上修改，请重载模板后再保存。");
            if (current && baselineFileStamp == null && !EditorUtility.IsDirty(current))
                ConfigFormAssetWrite.SyncExternalFile(current, null);
            if (TemplateIdentity(current) != baselineGuid ||
                (current ? EditorJsonUtility.ToJson(current) : null) != baselineJson)
                throw new InvalidOperationException("模板有其他修改，请重载后再保存。");

            return new TemplateWrite(draft, current, path, baselineFileStamp);
        }

        internal static ConfigFormLayout SavePreparedTemplate(TemplateWrite write)
        {
            if (write.Existing)
                ConfigFormAssetWrite.Commit(SaveTemplateUndo, new ScriptableObject[] { write.Existing }, write.ApplyExisting, write.VerifyExisting);
            else
                write.CreateIfNeeded(CreateTemplateUndo);
            ScheduleTemplateRefresh();
            return write.Result;
        }

        internal sealed class TemplateWrite
        {
            private readonly ConfigFormLayout draft;
            private readonly string path, fileStamp, baselineGuid;
            private string createdGuid, createdStamp;
            internal readonly ConfigFormLayout Existing;
            internal ConfigFormLayout Result { get; private set; }
            internal bool ChangesExisting => Existing && !Matches();

            internal TemplateWrite(ConfigFormLayout draft, ConfigFormLayout existing, string path, string fileStamp)
            {
                this.draft = draft;
                Existing = Result = existing;
                this.path = path;
                this.fileStamp = fileStamp;
                baselineGuid = TemplateIdentity(existing);
            }

            internal void CheckDiskBaseline()
            {
                if (baselineGuid == null)
                {
                    if (TemplatePath(draft.targetScript, true) != path)
                        throw new InvalidOperationException("此类型的布局已在别处创建，请重载后再保存。");
                    CheckVacant(path);
                    return;
                }
                if (!Existing || AssetDatabase.GetAssetPath(Existing) != path || TemplateIdentity(Existing) != baselineGuid ||
                    (fileStamp != null && ConfigFormAssetWrite.FileStamp(Existing) != fileStamp))
                    throw new InvalidOperationException("共享模板文件已变化，请重载模板。");
            }

            internal bool ApplyExisting()
            {
                if (!Existing) return false;
                CheckDiskBaseline();
                if (Matches()) return false;
                Existing.CopyFrom(draft);
                return true;
            }

            internal void VerifyExisting()
            {
                if (Existing && !Matches()) throw new InvalidOperationException("保存后的布局与草稿不一致。");
            }

            private bool Matches()
            {
                if (Existing.version != draft.version || Existing.targetScript != draft.targetScript ||
                    Existing.assetKind != draft.assetKind || Existing.coverTone != draft.coverTone) return false;
                using var left = new SerializedObject(Existing);
                using var right = new SerializedObject(draft);
                using var a = left.FindProperty("groups");
                using var b = right.FindProperty("groups");
                return SerializedProperty.DataEquals(a, b);
            }

            internal void CreateIfNeeded(string undoName)
            {
                if (Existing) return;
                CheckDiskBaseline();
                EnsureFolder(AssetRoot);
                Result = CreateTemplate(draft, path, undoName);
                createdGuid = TemplateIdentity(Result);
                createdStamp = ConfigFormAssetWrite.FileStamp(Result);
            }

            internal void UndoCreation()
            {
                if (createdGuid == null || !File.Exists(AbsolutePath(path))) return;
                var owned = ReadTemplate(path);
                if (TemplateIdentity(owned) != createdGuid || ConfigFormAssetWrite.FileStamp(owned) != createdStamp)
                    throw new IOException($"新模板又有修改，请检查 {path}");
                if (!AssetDatabase.DeleteAsset(path)) throw new IOException($"无法撤回新模板：{path}");
            }
        }

        internal static void ScheduleTemplateRefresh() => EditorApplication.delayCall += NotifyTemplatesChanged;
        private static void NotifyTemplatesChanged() => TemplatesChanged?.Invoke();

        private static string TemplatePath(MonoScript script, bool refresh = false)
        {
            var type = script ? script.GetClass() : null;
            if (!InspectorTargets.SupportsLayout(type) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string guid, out long localId))
                throw new InvalidOperationException("无法定位模板所绑定的配置脚本。");
            string filename = $"Form_{guid}_{localId}.asset";
            if (refresh || layoutPaths == null)
                layoutPaths = AssetDatabase.FindAssets("t:ConfigFormLayout", new[] { "Assets" })
                    .Select(AssetDatabase.GUIDToAssetPath).GroupBy(Path.GetFileName, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.Distinct().ToArray(), StringComparer.Ordinal);
            if (layoutPaths.TryGetValue(filename, out var paths))
            {
                if (paths.Length > 1) throw new InvalidOperationException("同一个脚本有多份布局，请保留一份。" + string.Join("\n",paths));
                if (File.Exists(AbsolutePath(paths[0]))) return paths[0];
            }
            return $"{AssetRoot}/{filename}";
        }

        private static ConfigFormLayout ReadTemplate(string path)
        {
            if (!HasProjectEntry(path) && !File.Exists(AbsolutePath(path))) return null;
            var template = AssetDatabase.LoadMainAssetAtPath(path) as ConfigFormLayout;
            if (!template) throw new InvalidOperationException($"模板路径已有其他资源：{path}");
            return template;
        }

        private static ConfigFormLayout CreateTemplate(ConfigFormLayout draft, string path, string undoName)
        {
            var created = ScriptableObject.CreateInstance<ConfigFormLayout>();
            string temporary = $"{AssetRoot}/ConfigForm_{Guid.NewGuid():N}.asset";
            try
            {
                created.CopyFrom(draft);
                created.name = Path.GetFileNameWithoutExtension(path);
                AssetDatabase.CreateAsset(created, temporary);
                if (!EditorUtility.IsPersistent(created)) throw new InvalidOperationException("保存模板未生成资源。");
                CheckVacant(path);
                string error = AssetDatabase.MoveAsset(temporary, path);
                if (!string.IsNullOrEmpty(error)) throw new IOException(error);
                Undo.RegisterCreatedObjectUndo(created, undoName);
                return created;
            }
            catch
            {
                if (created && EditorUtility.IsPersistent(created))
                {
                    string owned = AssetDatabase.GetAssetPath(created);
                    if ((owned == temporary || owned == path) && AssetDatabase.LoadMainAssetAtPath(owned) == created &&
                        !AssetDatabase.DeleteAsset(owned)) throw new IOException($"无法清理新建模板：{owned}");
                }
                throw;
            }
            finally
            {
                if (created && !EditorUtility.IsPersistent(created)) UnityEngine.Object.DestroyImmediate(created);
            }
        }

        private static bool HasProjectEntry(string path)
        {
            // The existing-assets option ignores recently deleted GUIDs in 2022.3 too.
            return !string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path,
                AssetPathToGUIDOptions.OnlyExistingAssets)) || Directory.Exists(AbsolutePath(path));
        }

        private static void CheckVacant(string path)
        {
            var absolute = AbsolutePath(path);
            if (HasProjectEntry(path) || File.Exists(absolute) || File.Exists(absolute + ".meta"))
                throw new InvalidOperationException("此类型已有其他模板，请重载后再保存。");
        }

        private static string AbsolutePath(string path) =>
            Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            int slash = path.LastIndexOf('/');
            if (slash < 0) throw new InvalidOperationException($"无法访问资源根目录：{path}");
            string parent = path[..slash];
            EnsureFolder(parent);
            if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, path[(slash + 1)..])))
                throw new InvalidOperationException($"无法创建资源目录：{path}");
        }
    }
}
