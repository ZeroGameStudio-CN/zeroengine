using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    public sealed class InspectorDraftSession : ScriptableObject, IDisposable
    {
        [SerializeField] private ScriptableObject source; [SerializeField] private string identity, stamp; [SerializeField] private ConfigFormValueDraft values;
        [NonSerialized] private ReviewSnapshot lastReview; [NonSerialized] private bool applying;

        public sealed class Change
        {
            internal readonly ConfigFormValueDraft.Change Value; internal Change(ConfigFormValueDraft.Change v) => Value = v;
            public string Path => Value.Path; public string Label => Value.Label; public string Before => Value.Before; public string After => Value.After; public bool IsStructured => Value.Structured;
        }
        public sealed class ReviewSnapshot
        {
            public IReadOnlyList<Change> Changes { get; }
            internal ReviewSnapshot(IEnumerable<ConfigFormValueDraft.Change> rows) => Changes = Array.AsReadOnly(rows.Select(r => new Change(r)).ToArray());
        }

        public ScriptableObject Source => source;
        public SerializedObject Data => values?.Available == true ? values.Data : throw new ObjectDisposedException(nameof(InspectorDraftSession));
        public ScriptableObject WorkingCopy => (ScriptableObject)Data.targetObject;
        private void Sync() { if (values?.Available == true && !values.Data.hasModifiedProperties) values.Data.UpdateIfRequiredOrScript(); }
        public bool HasChanges { get { Sync(); return values?.Available == true && values.CountChanges() > 0; } }
        private static string Key(ScriptableObject a) => a && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(a, out string g, out long id) ? $"{g}/{id}" : throw new InvalidOperationException("请选择已保存的配置主资产。");
        public static bool IsOpen(ScriptableObject a) => a && EditorUtility.IsPersistent(a) && Resources.FindObjectsOfTypeAll<InspectorDraftSession>().Any(s => s && s.identity == Key(a) && s.values != null);

        public static InspectorDraftSession Open(ScriptableObject asset)
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || !InspectorTargets.IsAsset(asset) || EditorUtility.IsDirty(asset)) throw new InvalidOperationException("请在编辑模式选择已保存的配置主资产。");
            ConfigFormWriteGuard.RequireWritable(asset);
            if (IsOpen(asset) || InspectorReview.HasPendingFor(asset) || Resources.FindObjectsOfTypeAll<ConfigFormWindow>().Any(w => w.IsEditing(asset))) throw new InvalidOperationException("该资产已有编辑草稿。");
            var s = CreateInstance<InspectorDraftSession>(); s.hideFlags = HideFlags.HideAndDontSave;
            try { s.source = asset; s.identity = Key(asset); s.Load(); return s; } catch { s.Dispose(); throw; }
        }

        private void Load()
        {
            var next = ConfigFormValueDraft.Open(source, requireWorkbench: false);
            try { if (Key(source) != identity || !InspectorTargets.IsAsset(source) || EditorUtility.IsDirty(source)) throw new InvalidOperationException("配置状态已变化。"); stamp = ConfigFormAssetWrite.FileStamp(source); }
            catch { next.Dispose(); throw; }
            values?.Dispose(); values = next; lastReview = null;
        }

        public void Reload()
        {
            if (applying) throw new InvalidOperationException("保存期间无法重载。");
            if (!this || values?.Available != true) throw new ObjectDisposedException(nameof(InspectorDraftSession));
            if (!InspectorTargets.IsAsset(source) || Key(source) != identity || EditorApplication.isPlayingOrWillChangePlaymode || EditorUtility.IsDirty(source)) throw new InvalidOperationException("请在编辑模式确认源资产已保存。");
            ConfigFormWriteGuard.RequireWritable(source); Load();
        }

        private List<ConfigFormValueDraft.Change> Check(ReviewSnapshot expected = null)
        {
            if (!this || values?.Available != true) throw new ObjectDisposedException(nameof(InspectorDraftSession));
            if (EditorApplication.isPlayingOrWillChangePlaymode || !InspectorTargets.IsAsset(source) || Key(source) != identity || EditorUtility.IsDirty(source) || stamp != ConfigFormAssetWrite.FileStamp(source)) throw new InvalidOperationException("源资产已变化。");
            ConfigFormWriteGuard.RequireWritable(source);
            if (Data.hasModifiedProperties) throw new InvalidOperationException("草稿存在未提交的编辑，请先应用属性修改。");
            if (expected != null && expected != lastReview) throw new InvalidOperationException("草稿已变化，请重新审查。");
            Sync();
            var cur = values.Review(null);
            if (cur.Any(c => c.Conflict)) throw new InvalidOperationException("源字段已变化。");
            if (expected != null && (cur.Count != expected.Changes.Count || !cur.Zip(expected.Changes, (a, b) => a.Path == b.Path && a.DraftHash == b.Value.DraftHash).All(ok => ok))) throw new InvalidOperationException("草稿已变化，请重新审查。");
            return cur;
        }

        public ReviewSnapshot Review() => applying ? throw new InvalidOperationException("保存期间无法审查。") : lastReview = new ReviewSnapshot(Check());

        public void Revert(ReviewSnapshot review, string path)
        {
            if (applying) throw new InvalidOperationException("保存期间无法撤回。"); Check(review ?? throw new InvalidOperationException("请先审查草稿。"));
            var c = review.Changes.SingleOrDefault(r => r.Path == path) ?? throw new ArgumentException("请选择顶层字段。", nameof(path));
            Undo.RecordObject(WorkingCopy, "撤回配置草稿修改"); values.RevertDraft(c.Value); lastReview = null;
        }

        public int Apply(ReviewSnapshot review, Action<ScriptableObject> validate = null)
        {
            if (applying) throw new InvalidOperationException("请勿重复保存。"); Check(review ?? throw new InvalidOperationException("请先审查草稿。"));
            if (review.Changes.Count == 0) return 0;
            applying = true;
            try { validate?.Invoke(WorkingCopy); Check(review); lastReview = null; int n = values.Save(null, review.Changes.Select(c => c.Value).ToArray()); try { Load(); } catch (Exception ex) { values?.Dispose(); values = null; throw new InvalidOperationException("源资产已写入，但刷新草稿失败，请重新打开窗口。", ex); } return n; }
            finally { applying = false; }
        }

        private void OnDisable() => values?.Unbind();
        private void OnDestroy() { values?.Dispose(); values = null; lastReview = null; }
        public void Dispose() { if (applying) throw new InvalidOperationException("保存期间无法关闭。"); if (this) DestroyImmediate(this); }
    }
}
