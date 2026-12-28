using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    [Serializable]
    internal sealed class ConfigFormValueDraft : IDisposable
    {
        [Serializable]
        private sealed class Field
        {
            public string path, label, signature;
            public uint sourceHash, draftHash;
        }

        internal sealed class Change
        {
            internal string Path, Label, Group, Signature, Before, After, Current;
            internal uint DraftHash, LiveHash;
            internal bool Structured, Conflict;
        }

        [SerializeField] private ScriptableObject target, original, working;
        [SerializeField] private string sourceFileStamp;
        [SerializeField] private bool requireWorkbench = true;
        [SerializeField] private List<Field> fields = new();
        [NonSerialized] private SerializedObject baseline, values;

        internal SerializedObject Data => values ??= new SerializedObject(working);
        internal SerializedObject Baseline => baseline ??= new SerializedObject(original);
        internal bool Available => target && original && working;

        internal static ConfigFormValueDraft Open(ScriptableObject target, bool requireWorkbench = true)
        {
            // A clean Editor object can still precede a file changed outside Unity before this window opened.
            string stamp = EditorUtility.IsDirty(target) ? ConfigFormAssetWrite.FileStamp(target)
                : ConfigFormAssetWrite.SyncExternalFile(target, null);
            var session = new ConfigFormValueDraft { target = target, sourceFileStamp = stamp, requireWorkbench = requireWorkbench };
            try
            {
                session.original = Copy(target);
                session.working = Copy(target);
                using var source = new SerializedObject(target);
                foreach (var field in ConfigFormLayout.ReadFields(source))
                {
                    using var live = source.FindProperty(field.Path);
                    using var copy = session.Data.FindProperty(field.Path);
                    session.fields.Add(new Field { path = field.Path, label = field.Label, signature = field.Signature,
                        sourceHash = live.contentHash, draftHash = copy.contentHash });
                }
                return session;
            }
            catch { session.Dispose(); throw; }
        }

        private static ScriptableObject Copy(ScriptableObject asset)
        {
            var copy = UnityEngine.Object.Instantiate(asset);
            copy.hideFlags = HideFlags.HideInHierarchy | HideFlags.DontSave;
            return copy;
        }

        internal int CountChanges()
        {
            if (!Available) return 0;
            int count = 0;
            foreach (var field in fields)
            {
                using var property = Data.FindProperty(field.path);
                if (property == null || property.contentHash != field.draftHash) count++;
            }
            return count;
        }

        private bool TargetEditable => requireWorkbench ? InspectorTargets.CanEditAsset(target) : InspectorTargets.IsAsset(target);

        internal List<Change> Review(ConfigFormLayout layout)
        {
            if (!Available || !TargetEditable) throw new InvalidOperationException("请重新打开配置资产。");
            if (Data.hasModifiedProperties) Data.ApplyModifiedProperties();
            var slots = new Dictionary<string, (string Label, string Group)>(StringComparer.Ordinal);
            if (layout)
                foreach (var group in layout.groups.Where(group => group?.fields != null))
                    foreach (var slot in group.fields.Where(slot => !string.IsNullOrEmpty(slot?.path)))
                        slots[slot.path] = (slot.label, group.label);

            var changes = new List<Change>();
            using var source = new SerializedObject(target);
            foreach (var field in fields)
            {
                using var edited = Data.FindProperty(field.path);
                using var prior = Baseline.FindProperty(field.path);
                if (edited == null || prior == null) throw new InvalidOperationException($"配置结构已变化：{field.label}");
                if (edited.contentHash == field.draftHash) continue;
                using var live = source.FindProperty(field.path);
                slots.TryGetValue(field.path, out var names);
                changes.Add(new Change
                {
                    Path = field.path, Label = string.IsNullOrWhiteSpace(names.Label) ? field.label : names.Label,
                    Group = string.IsNullOrWhiteSpace(names.Group) ? "未分组" : names.Group,
                    Signature = field.signature, Before = Describe(prior), After = Describe(edited), DraftHash = edited.contentHash,
                    Structured = IsStructured(edited), Current = live == null ? "字段已移除" : Describe(live),
                    LiveHash = live?.contentHash ?? 0,
                    Conflict = live == null || $"{live.propertyType}:{live.type}" != field.signature ||
                        live.contentHash != field.sourceHash
                });
            }
            return changes;
        }

        internal List<Change> ReviewForConfirmation(ConfigFormLayout layout)
        {
            sourceFileStamp = ConfigFormAssetWrite.SyncExternalFile(target, sourceFileStamp);
            return Review(layout);
        }

        internal void RevertDraft(Change reviewed)
        {
            var field = fields.Find(item => item.path == reviewed.Path);
            using var edited = Data.FindProperty(reviewed.Path);
            using var prior = Baseline.FindProperty(reviewed.Path);
            if (reviewed.Conflict || field == null || edited == null || prior == null || edited.contentHash != reviewed.DraftHash)
                throw new InvalidOperationException("此字段已变化，请重新核对。");
            Data.CopyFromSerializedPropertyIfDifferent(prior);
            using var copy = Data.FindProperty(field.path);
            RemapSelfReferences(copy, original, working);
            Data.ApplyModifiedPropertiesWithoutUndo();
            using var restored = Data.FindProperty(field.path);
            field.draftHash = restored.contentHash;
        }

        internal void AcceptSource(Change reviewed)
        {
            if (!reviewed.Conflict || !TargetEditable) throw new InvalidOperationException("请重新核对源资产。");
            sourceFileStamp = ConfigFormAssetWrite.SyncExternalFile(target, sourceFileStamp);
            var field = fields.FirstOrDefault(item => item.path == reviewed.Path);
            using var source = new SerializedObject(target);
            using var live = source.FindProperty(reviewed.Path);
            using var edited = Data.FindProperty(reviewed.Path);
            if (field == null || live == null || edited == null || $"{live.propertyType}:{live.type}" != field.signature ||
                live.contentHash != reviewed.LiveHash || edited.contentHash != reviewed.DraftHash)
                throw new InvalidOperationException("此字段又有变化，请重新核对后选择保留的值。");
            CopyLive(Baseline, original);
            CopyLive(Data, working);
            field.sourceHash = live.contentHash;
            using var accepted = Data.FindProperty(field.path);
            field.draftHash = accepted.contentHash;

            void CopyLive(SerializedObject destination, ScriptableObject clone)
            {
                destination.CopyFromSerializedPropertyIfDifferent(live);
                using var copy = destination.FindProperty(field.path);
                RemapSelfReferences(copy, target, clone);
                destination.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        internal int Save(ConfigFormLayout layout, IReadOnlyList<Change> reviewed) => SaveWithTemplate(layout, reviewed, null);

        internal int SaveWithTemplate(ConfigFormLayout layout, IReadOnlyList<Change> reviewed, InspectorLayoutStore.TemplateWrite template)
        {
            var current = ReviewForConfirmation(layout);
            if (reviewed == null || current.Count != reviewed.Count || !current.Zip(reviewed,
                    (a, b) => a.Path == b.Path && a.DraftHash == b.DraftHash).All(same => same))
                throw new InvalidOperationException("草稿在审查后又有修改，请重新审查。");
            if (current.Count == 0)
            {
                if (template != null) InspectorLayoutStore.SavePreparedTemplate(template);
                return 0;
            }
            var conflict = current.FirstOrDefault(change => change.Conflict);
            if (conflict != null) throw new InvalidOperationException($"「{conflict.Label}」的源值已变化，请重新核对并选择保留的值。");
            template?.CheckDiskBaseline();
            using var proposed = new SerializedObject(working);
            foreach (var change in current)
            {
                using var property = proposed.FindProperty(change.Path);
                ConfigFormChangeReview.CheckDraftValue(target, property);
                RemapSelfReferences(property, working, target);
            }
            bool changeLayout = template?.ChangesExisting == true;
            var assets = changeLayout ? new ScriptableObject[] { target, template.Existing } : new[] { target };
            string undo = template == null ? ConfigFormPreview.SaveValuesUndo : ConfigFormPreview.SaveValuesAndTemplateUndo;
            var written = ConfigFormAssetWrite.CommitWithFinalizer(undo, assets, () =>
            {
                using var destination = new SerializedObject(target);
                foreach (var change in current)
                {
                    using var field = proposed.FindProperty(change.Path);
                    destination.CopyFromSerializedPropertyIfDifferent(field);
                }
                bool changed = destination.ApplyModifiedPropertiesWithoutUndo();
                if (changeLayout) changed |= template.ApplyExisting();
                return changed;
            }, () =>
            {
                using var destination = new SerializedObject(target);
                foreach (var change in current)
                {
                    using var actual = destination.FindProperty(change.Path);
                    using var expected = proposed.FindProperty(change.Path);
                    if (!SerializedProperty.DataEquals(actual, expected))
                        throw new InvalidOperationException($"「{change.Label}」的校验结果与所审草稿不同。");
                }
                template?.VerifyExisting();
            }, () => template?.CreateIfNeeded(undo), () => template?.UndoCreation());
            if (template != null && written) InspectorLayoutStore.ScheduleTemplateRefresh();
            return written ? current.Count : 0;
        }

        private static void RemapSelfReferences(SerializedProperty root, ScriptableObject clone, ScriptableObject source)
        {
            using var item = root.Copy();
            using var end = item.GetEndProperty(true);
            HashSet<long> visited = null;
            do
            {
                if (item.propertyType == SerializedPropertyType.ObjectReference && item.objectReferenceValue == clone)
                    item.objectReferenceValue = source;
                bool enter = item.propertyType == SerializedPropertyType.Generic;
                if (item.propertyType == SerializedPropertyType.ManagedReference && item.managedReferenceValue != null)
                    enter = (visited ??= new HashSet<long>()).Add(item.managedReferenceId);
                if (!item.Next(enter)) break;
            } while (!SerializedProperty.EqualContents(item, end));
        }

        private static bool IsStructured(SerializedProperty property) =>
            property.propertyType is SerializedPropertyType.Generic or SerializedPropertyType.ManagedReference or
                SerializedPropertyType.AnimationCurve or SerializedPropertyType.Gradient || property.isArray && property.propertyType != SerializedPropertyType.String;

        internal static string Describe(SerializedProperty property)
        {
            if (property.isArray && property.propertyType != SerializedPropertyType.String) return $"{property.arraySize} 项";
            switch (property.propertyType)
            {
                case SerializedPropertyType.ObjectReference:
                    var referenced = property.objectReferenceValue;
                    if (!referenced)
                    {
#if UNITY_6000_6_OR_NEWER
                        return property.objectReferenceEntityIdValue == default ? "空" : "引用已丢失";
#else
                        return property.objectReferenceInstanceIDValue == 0 ? "空" : "引用已丢失";
#endif
                    }
                    string assetPath = AssetDatabase.GetAssetPath(referenced);
                    if (AssetDatabase.IsSubAsset(referenced) &&
                        AssetDatabase.TryGetGUIDAndLocalFileIdentifier(referenced, out string _, out long localId))
                        return $"{referenced.name}  ·  {assetPath}  #{localId}";
                    return string.IsNullOrEmpty(assetPath) ? referenced.name : $"{referenced.name}  ·  {assetPath}";
                case SerializedPropertyType.Boolean: return property.boolValue ? "是" : "否";
                case SerializedPropertyType.String: return property.stringValue.Length == 0 ? "空字符串" : property.stringValue;
                case SerializedPropertyType.Enum:
                    int index = property.enumValueIndex;
                    return index >= 0 && index < property.enumDisplayNames.Length ? property.enumDisplayNames[index] : property.longValue.ToString();
                case SerializedPropertyType.Float:
                    return property.numericType == SerializedPropertyNumericType.Double
                        ? property.doubleValue.ToString("R", CultureInfo.InvariantCulture) : property.floatValue.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.Color:
                    var color = property.colorValue;
                    Color decoded = (Color32)color;
                    return decoded.Equals(color) ? "#" + ColorUtility.ToHtmlStringRGBA(color)
                        : FormattableString.Invariant($"RGBA({color.r:R}, {color.g:R}, {color.b:R}, {color.a:R})");
                case SerializedPropertyType.Vector2: return property.vector2Value.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.Vector3: return property.vector3Value.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.Vector4: return property.vector4Value.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.Quaternion: return property.quaternionValue.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.Rect: return property.rectValue.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.Bounds: return property.boundsValue.ToString("R", CultureInfo.InvariantCulture);
                case SerializedPropertyType.ManagedReference:
                    return property.managedReferenceValue?.GetType().Name ?? "空";
                case SerializedPropertyType.Generic: return ObjectNames.NicifyVariableName(property.type);
                case SerializedPropertyType.Gradient: return "渐变";
                case SerializedPropertyType.AnimationCurve: return $"{property.animationCurveValue.length} 个关键帧";
                default: return Convert.ToString(property.boxedValue, CultureInfo.InvariantCulture) ?? property.displayName;
            }
        }

        internal void Unbind()
        {
            values?.Dispose();
            baseline?.Dispose();
            values = null;
            baseline = null;
        }

        public void Dispose()
        {
            Unbind();
            if (working) { Undo.ClearUndo(working); UnityEngine.Object.DestroyImmediate(working); }
            if (original) UnityEngine.Object.DestroyImmediate(original);
            working = null;
            original = null;
        }
    }
}
