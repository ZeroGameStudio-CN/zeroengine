using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    /// <summary>Source classification is registered by the project, never supplied by the caller.</summary>
    public enum InspectorFieldOrigin { Unknown, Authored, Generated }

    [Serializable]
    public sealed class InspectorReviewTarget
    {
        public string key, name, assetGuid, field, label, origin, source, current, fingerprint;
        public long localId;
    }

    [Serializable]
    public sealed class InspectorProposal
    {
        public string id, name, field, before, after;
    }

    /// <summary>Session-only, explicit allowlist. No command to register, apply or export a write.</summary>
    public static class InspectorReview
    {
        private sealed class Registration : IDisposable
        {
            internal readonly string Id = Guid.NewGuid().ToString("N");
            internal ScriptableObject Asset;
            internal string Key, Caption, Path, Source, GuidText;
            internal long LocalId;
            internal InspectorFieldOrigin Origin;

            public void Dispose()
            {
                Entries.Remove(this);
                if (pending?.Owner == this) pending = null;
            }
        }

        private sealed class Pending
        {
            internal Registration Owner;
            internal string Id, Fingerprint;
            internal bool Interrupted;
            internal ConfigFormChangeSet Changes;
        }

        private static readonly List<Registration> Entries = new();
        private static Pending pending;
        private static bool applying;

        /// <summary>Register only fields the project is prepared to disclose for this session.</summary>
        public static IDisposable Register(ScriptableObject asset, string key, string caption, string field,
            InspectorFieldOrigin origin, string source)
        {
            if (!InspectorTargets.IsAsset(asset) || !AssetDatabase.IsMainAsset(asset) || string.IsNullOrWhiteSpace(key) ||
                string.IsNullOrWhiteSpace(caption) || string.IsNullOrWhiteSpace(field) ||
                string.IsNullOrWhiteSpace(source) || !AssetDatabase.GetAssetPath(asset).StartsWith("Assets/", StringComparison.Ordinal) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId))
                throw new ArgumentException("请登记持久化配置、来源与可公开的字段。");
            if (Entries.Any(x => x.GuidText == guid && x.LocalId == localId && x.Path == field))
                throw new InvalidOperationException("同一资产字段已有来源登记。");
            var entry = new Registration { Key = key, Caption = caption, Asset = asset, Path = field,
                Origin = origin, Source = source, GuidText = guid, LocalId = localId };
            Field(entry);
            Entries.Add(entry);
            return entry;
        }

        public static InspectorReviewTarget[] Resolve(string key)
        {
            RequireActive();
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("请提供明确的配置名称或 ID。");
            return Entries.Where(x => x.Key == key || x.Caption == key)
                .OrderBy(x => x.GuidText, StringComparer.Ordinal).ThenBy(x => x.LocalId)
                .ThenBy(x => x.Path, StringComparer.Ordinal).Select(Describe).ToArray();
        }

        /// <summary>Queues a single in-memory proposal. Only the local review window can approve it.</summary>
        public static InspectorProposal Draft(string fingerprint, string expected, string value)
        {
            RequireActive();
            if (pending != null || applying) throw new InvalidOperationException("请先在本机审阅或放弃待处理草稿。");
            if (string.IsNullOrEmpty(fingerprint) || value == null || value.Length > 1024)
                throw new ArgumentException("请选择唯一目标并提供有效的新值。");
            var entry = Entries.SingleOrDefault(x => x.Id == fingerprint.Split('.')[0]);
            if (entry == null) throw new InvalidOperationException("目标没有登记或登记已失效，请重新定位。");
            if (ConfigFormWriteGuard.Find(entry.Asset) != null)
                throw new InvalidOperationException(ConfigFormWriteGuard.Heading + "。" + ConfigFormWriteGuard.Guidance);
            if (InspectorDraftSession.IsOpen(entry.Asset))
                throw new InvalidOperationException("此配置正在专用编辑器中编辑，请先关闭对应草稿。");
            var target = Describe(entry);
            if (target.fingerprint != fingerprint || target.current != expected)
                throw new InvalidOperationException("来源或原值已变化，请重新定位。");
            if (entry.Origin != InspectorFieldOrigin.Authored)
                throw new InvalidOperationException("只读字段，请在作者源处理。" + entry.Source);
            var changes = ConfigFormChangeReview.Create(entry.Asset);
            var change = ConfigFormChangeReview.Draft(entry.Asset, Field(entry), value);
            if (change.before != expected || change.before == change.after)
                throw new InvalidOperationException("原值已变化或新值与原值相同。");
            changes.changes.Add(change);
            string issue = ConfigFormChangeReview.Validate(changes);
            if (issue != null) throw new InvalidOperationException(issue);
            pending = new Pending { Owner = entry, Fingerprint = fingerprint,
                Id = Guid.NewGuid().ToString("N"), Changes = changes };
            return Current;
        }

        public static bool HasRegisteredFields => Entries.Count > 0;
        public static bool HasPendingProposal => pending != null;
        internal static bool HasPendingFor(ScriptableObject asset) => pending != null && pending.Owner.Asset == asset;

        internal static string PendingId => pending?.Id;
        internal static string PendingSignature => pending?.Changes.changes[0].signature;

        internal static InspectorProposal Current
        {
            get
            {
                if (pending == null) return null;
                var change = pending.Changes.changes[0];
                return new InspectorProposal { id = pending.Id, name = pending.Owner.Caption,
                    field = change.propertyPath, before = change.before, after = change.after };
            }
        }

        internal static string Source => pending?.Owner.Source;
        internal static string Path => pending == null ? "" : AssetDatabase.GetAssetPath(pending.Owner.Asset);
        internal static string Label => pending == null ? "" : Field(pending.Owner).Label;

        internal static void ClearPending() => pending = null;

        internal static void Reject(string id)
        {
            if (!applying && pending != null && pending.Id == id) pending = null;
        }

        internal static string Check(string id)
        {
            if (applying) return "配置正在保存。";
            if (pending == null || pending.Id != id) return "草稿已失效。";
            // Check is local to the Editor. Draft returns only the short message
            // so command clients never receive paths or recovery diagnostics.
            string recovery = ConfigFormWriteGuard.Find(pending.Owner.Asset);
            if (recovery != null) return recovery;
            if (pending.Interrupted) return "上次保存中断。请核对来源并放弃本稿，然后重新起草。";
            try
            {
                RequireActive();
                if (Describe(pending.Owner).fingerprint != pending.Fingerprint)
                    return "目标、字段或源文件已经变化，请放弃草稿后重新定位。";
                return ConfigFormChangeReview.Validate(pending.Changes);
            }
            catch (Exception ex) { return ex.Message; }
        }

        internal static string Accept(string id)
        {
            string problem = Check(id);
            if (problem != null) throw new InvalidOperationException(problem);
            var plan = pending;
            // A failed write keeps the proposal available for inspection. Reentrant
            // saves are blocked. A registration revoked during the write stays revoked.
            applying = true;
            try
            {
                string observed = ConfigFormChangeReview.ApplySingle(plan.Changes);
                if (ReferenceEquals(pending, plan)) pending = null;
                return observed;
            }
            catch
            {
                // Preserve the failed proposal for comparison, but never replay the same
                // confirmation after an I/O failure, rollback or uncertain result.
                if (ReferenceEquals(pending, plan)) plan.Interrupted = true;
                throw;
            }
            finally { applying = false; }
        }

        private static void RequireActive()
        {
            if (!InspectorWorkbench.Enabled || EditorApplication.isCompiling || EditorApplication.isUpdating)
                throw new InvalidOperationException("未启用共享 Inspector 或编辑器正在更新。");
        }

        private static ConfigFormField Field(Registration entry)
        {
            if (!entry.Asset || !InspectorTargets.IsAsset(entry.Asset) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(entry.Asset, out string guid, out long localId) ||
                guid != entry.GuidText || localId != entry.LocalId ||
                !AssetDatabase.GetAssetPath(entry.Asset).StartsWith("Assets/", StringComparison.Ordinal))
                throw new InvalidOperationException("原配置已移除或身份已变化。");
            foreach (var field in ConfigFormChangeReview.FieldsForReview(entry.Asset))
                if (field.Path == entry.Path) return field;
            throw new InvalidOperationException("该字段不支持标量审阅或字段已经移除。");
        }

        private static InspectorReviewTarget Describe(Registration entry)
        {
            var field = Field(entry);
            if (EditorUtility.IsDirty(entry.Asset))
                throw new InvalidOperationException(entry.Caption + " 存在未保存的修改。");
            var target = new InspectorReviewTarget { key = entry.Key, name = entry.Caption, assetGuid = entry.GuidText,
                localId = entry.LocalId, field = field.Path, label = field.Label, origin = entry.Origin.ToString(),
                source = entry.Source, current = ConfigFormChangeReview.Read(entry.Asset, field) };
            using var sha = SHA256.Create();
            string stamp = JsonUtility.ToJson(target) + "\n" + AssetDatabase.GetAssetPath(entry.Asset) + "\n" +
                field.Signature + "\n" + ConfigFormAssetWrite.FileStamp(entry.Asset);
            target.fingerprint = entry.Id + "." + Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(stamp)));
            return target;
        }
    }
}
