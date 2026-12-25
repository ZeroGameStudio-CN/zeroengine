using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ZeroEngine.Inspector
{
    [Serializable]
    internal sealed class ConfigFormChangeSet
    {
        public int version = 1;
        public string scriptGuid;
        public long scriptLocalId;
        public List<ConfigFormChange> changes = new();
    }

    [Serializable]
    internal sealed class ConfigFormChange
    {
        public string assetGuid;
        public long assetLocalId;
        public string propertyPath;
        public string signature;
        public string sourceFileStamp;
        public string before;
        public string after;
    }

    internal static class ConfigFormChangeReview
    {
        internal const string UndoLabel = "应用配置改动清单";
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        private enum ValueKind { Unsupported, Int32, Int64, Float, Double, Boolean, String }

        internal static bool CanCompare(IReadOnlyList<ScriptableObject> assets)
        {
            if (assets.Count < 2 || !InspectorTargets.IsAsset(assets[0])) return false;
            var type = assets[0].GetType();
            return assets.All(asset => asset && asset.GetType() == type && InspectorTargets.IsAsset(asset));
        }

        internal static ConfigFormChangeSet Create(ScriptableObject asset)
        {
            GetScriptIdentity(asset, out string guid, out long localId);
            return new ConfigFormChangeSet { scriptGuid = guid, scriptLocalId = localId };
        }

        internal static ConfigFormField[] Fields(IReadOnlyList<ScriptableObject> assets)
        {
            if (!CanCompare(assets)) return Array.Empty<ConfigFormField>();
            return CommonFields(assets);
        }

        internal static ConfigFormField[] FieldsForReview(ScriptableObject asset) =>
            CommonFields(new[] { asset });

        private static ConfigFormField[] CommonFields(IReadOnlyList<ScriptableObject> assets)
        {
            using var sample = new SerializedObject(assets[0]);
            var fields = ConfigFormLayout.ReadFields(sample).Where(field =>
            {
                using var property = sample.FindProperty(field.Path);
                return Kind(property) != ValueKind.Unsupported;
            }).ToList();
            foreach (var asset in assets.Skip(1))
            {
                using var serialized = new SerializedObject(asset);
                var visible = ConfigFormLayout.ReadFields(serialized).ToDictionary(f => f.Path);
                fields.RemoveAll(f => !visible.TryGetValue(f.Path, out var candidate) || candidate.Signature != f.Signature);
            }

            // Shared templates contribute labels and field order. Unassigned fields stay available.
            var layout = InspectorLayoutStore.Load(assets[0]);
            if (!layout || layout.groups == null ||
                !ConfigFormLayoutResolver.Resolve(ConfigFormLayout.ReadFields(sample), layout.groups).CanEdit)
                return fields.ToArray();

            var available = fields.ToDictionary(field => field.Path);
            var ordered = new List<ConfigFormField>();
            foreach (var group in layout.groups)
            {
                foreach (var slot in group.fields)
                {
                    if (!available.Remove(slot.path, out var field)) continue;
                    string label = string.IsNullOrWhiteSpace(slot.label) ? field.Label : slot.label;
                    ordered.Add(new ConfigFormField(field.Path, label, field.Signature));
                }
            }
            ordered.AddRange(fields.Where(field => available.ContainsKey(field.Path)));
            return ordered.ToArray();
        }

        internal static string Read(ScriptableObject asset, ConfigFormField field)
        {
            using var serialized = new SerializedObject(asset);
            using var property = serialized.FindProperty(field.Path);
            return Value(Readable(property, field.Signature));
        }

        internal static ConfigFormChange Draft(ScriptableObject asset, ConfigFormField field, string text)
        {
            if (!InspectorTargets.IsAsset(asset) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId))
                throw new InvalidOperationException("配置资产已移除或不再可编辑。");
            using var serialized = new SerializedObject(asset);
            using var property = serialized.FindProperty(field.Path);
            var kind = Readable(property, field.Signature);
            string after = Normalize(kind.Kind, text);
            CheckBounds(asset, field.Path, kind.Kind, after);

            return new ConfigFormChange
            {
                assetGuid = guid,
                assetLocalId = localId,
                propertyPath = field.Path,
                signature = field.Signature,
                sourceFileStamp = ConfigFormAssetWrite.FileStamp(asset),
                before = Value(kind),
                after = after
            };
        }

        internal static string AssetName(ConfigFormChange change)
        {
            string path = AssetDatabase.GUIDToAssetPath(change.assetGuid);
            return string.IsNullOrEmpty(path) ? "资源已移除" : System.IO.Path.GetFileNameWithoutExtension(path);
        }

        internal static ScriptableObject LoadAsset(ConfigFormChange change) =>
            AssetDatabase.LoadMainAssetAtPath(AssetDatabase.GUIDToAssetPath(change.assetGuid)) as ScriptableObject;

        internal static string Validate(ConfigFormChangeSet set)
        {
            try { Prepare(set); return null; }
            catch (InvalidOperationException error) { return error.Message; }
        }

        internal static int Apply(ConfigFormChangeSet set, bool requireUnchangedSource = false) =>
            ApplyVerified(set, requireUnchangedSource, out _);

        internal static string ApplySingle(ConfigFormChangeSet set)
        {
            if (set?.changes?.Count != 1)
                throw new InvalidOperationException("请确认一项明确的配置改动。");
            ApplyVerified(set, true, out string verified);
            return verified;
        }

        private static int ApplyVerified(ConfigFormChangeSet set, bool requireUnchangedSource, out string verified)
        {
            string observed = null;
            if (!ConfigFormPreview.IsActive) throw new InvalidOperationException("请在编辑模式先启用共享配置。");
            var targets = Prepare(set);
            foreach (var target in targets)
            {
                string stamp = target.Changes[0].sourceFileStamp;
                if (requireUnchangedSource && (EditorUtility.IsDirty(target.Asset) ||
                    ConfigFormAssetWrite.FileStamp(target.Asset) != stamp))
                    throw new InvalidOperationException("源文件或目标已变化，请重新审阅。");
                if (!requireUnchangedSource) ConfigFormAssetWrite.SyncExternalFile(target.Asset, stamp);
            }
            targets = Prepare(set);
            ConfigFormAssetWrite.Commit(UndoLabel, targets.Select(target => target.Asset).ToArray(), () =>
            {
                foreach (var target in targets)
                {
                    using var serialized = new SerializedObject(target.Asset);
                    foreach (var change in target.Changes)
                    {
                        using var property = serialized.FindProperty(change.propertyPath);
                        var value = Readable(property, change.signature);
                        if (Value(value) != change.before) throw Stale(target.Asset, change);
                        Set(value, change.after);
                    }
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }
                return true;
            }, () =>
            {
                foreach (var target in targets)
                {
                    using var serialized = new SerializedObject(target.Asset);
                    foreach (var change in target.Changes)
                    {
                        using var property = serialized.FindProperty(change.propertyPath);
                        // Commit runs this verifier before and after the save. Only the final,
                        // verified serialized value can be returned to the review window.
                        observed = Value(Readable(property, change.signature));
                        if (observed != change.after)
                            throw new InvalidOperationException($"保存时的校验调整了 {target.Asset.name} 的字段 {change.propertyPath}。");
                    }
                }
            });
            verified = observed;
            return set.changes.Count;
        }

        private static List<Target> Prepare(ConfigFormChangeSet set)
        {
            if (set == null || set.version != 1 || !IsGuid(set.scriptGuid) ||
                set.changes == null || set.changes.Count == 0)
                throw new InvalidOperationException("改动清单为空或格式不受支持。");

            var targets = new Dictionary<string, Target>(StringComparer.Ordinal);
            foreach (var change in set.changes)
            {
                if (change == null || !IsGuid(change.assetGuid) || string.IsNullOrEmpty(change.propertyPath) ||
                    string.IsNullOrEmpty(change.signature) || change.before == null || change.after == null)
                    throw new InvalidOperationException("清单里有缺少资产、字段或数值的条目。");
                if (!targets.TryGetValue(change.assetGuid, out var target))
                {
                    var asset = LoadAsset(change);
                    if (!InspectorTargets.IsAsset(asset) ||
                        !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId) ||
                        guid != change.assetGuid || localId != change.assetLocalId)
                        throw new InvalidOperationException($"找不到原目标资产：{AssetName(change)}。");
                    GetScriptIdentity(asset, out string scriptGuid, out long scriptLocalId);
                    if (scriptGuid != set.scriptGuid || scriptLocalId != set.scriptLocalId)
                        throw new InvalidOperationException($"配置类型已变化：{asset.name}。");
                    using var source = new SerializedObject(asset);
                    target = new Target(asset, ConfigFormLayout.ReadFields(source));
                    targets.Add(guid, target);
                }

                if (!target.Paths.Add(change.propertyPath) ||
                    !target.Fields.TryGetValue(change.propertyPath, out var field) || field.Signature != change.signature)
                    throw new InvalidOperationException($"{target.Asset.name} 中的字段 {change.propertyPath} 重复、缺失或类型已变。");
                if (!AssetDatabase.TryGetGUIDAndLocalFileIdentifier(target.Asset, out string _, out long assetId) ||
                    assetId != change.assetLocalId)
                    throw new InvalidOperationException($"{target.Asset.name} 的资源标识已变。");

                using var serialized = new SerializedObject(target.Asset);
                using var property = serialized.FindProperty(change.propertyPath);
                var value = Readable(property, change.signature);
                if (Value(value) != change.before) throw Stale(target.Asset, change);
                if (Normalize(value.Kind, change.after) != change.after || change.before == change.after)
                    throw new InvalidOperationException($"{target.Asset.name} 的改动数值格式无效或重复当前值。");
                CheckBounds(target.Asset, change.propertyPath, value.Kind, change.after);
                if (target.Changes.Count != 0 && target.Changes[0].sourceFileStamp != change.sourceFileStamp)
                    throw new InvalidOperationException($"{target.Asset.name} 的字段来自不同版本，请重新核对。");
                target.Changes.Add(change);
            }
            return targets.Values.ToList();
        }

        private static bool IsGuid(string value) => Guid.TryParseExact(value, "N", out _);

        private static void GetScriptIdentity(ScriptableObject asset, out string guid, out long localId)
        {
            if (!InspectorTargets.IsAsset(asset) ||
                !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(MonoScript.FromScriptableObject(asset), out guid, out localId))
                throw new InvalidOperationException("无法识别配置的脚本类型。");
        }

        private static InvalidOperationException Stale(ScriptableObject asset, ConfigFormChange change) =>
            new($"{asset.name} 的 {FieldName(change.propertyPath)} 已被修改，请重载后复核清单。");

        private static string FieldName(string path)
        {
            const string suffix = ">k__BackingField";
            return ObjectNames.NicifyVariableName(path.StartsWith("<", StringComparison.Ordinal) &&
                path.EndsWith(suffix, StringComparison.Ordinal) ? path.Substring(1, path.Length - suffix.Length - 1) : path);
        }

        internal static void CheckDraftValue(ScriptableObject asset, SerializedProperty property)
        {
            var kind = Kind(property);
            if (kind == ValueKind.Unsupported) return;
            CheckBounds(asset, property.propertyPath, kind, Normalize(kind, Value((property, kind))));
        }

        private static void CheckBounds(ScriptableObject asset, string path, ValueKind kind, string text)
        {
            if (kind is ValueKind.Boolean or ValueKind.String) return;
            FieldInfo field = null;
            for (var type = asset.GetType(); type != null && field == null; type = type.BaseType)
                field = type.GetField(path, BindingFlags.Instance | BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field == null) return;
            double number = double.Parse(text, Culture);
            if (field.GetCustomAttribute<RangeAttribute>() is { } range && (number < range.min || number > range.max))
                throw new InvalidOperationException($"{asset.name} 的 {FieldName(path)} 允许值为 {range.min} 到 {range.max}。");
            if (field.GetCustomAttribute<MinAttribute>() is { } min && number < min.min)
                throw new InvalidOperationException($"{asset.name} 的 {FieldName(path)} 最小值为 {min.min}。");
        }

        private static (SerializedProperty Property, ValueKind Kind) Readable(SerializedProperty property, string signature)
        {
            if (property == null || $"{property.propertyType}:{property.type}" != signature ||
                Kind(property) == ValueKind.Unsupported)
                throw new InvalidOperationException("字段已移除、类型已变化，或当前格式不支持作为批量草稿。");
            return (property, Kind(property));
        }

        private static ValueKind Kind(SerializedProperty property)
        {
            if (property == null) return ValueKind.Unsupported;
            return property.propertyType switch
            {
                SerializedPropertyType.Boolean => ValueKind.Boolean,
                SerializedPropertyType.String => ValueKind.String,
                SerializedPropertyType.Integer when property.numericType == SerializedPropertyNumericType.Int32 => ValueKind.Int32,
                SerializedPropertyType.Integer when property.numericType == SerializedPropertyNumericType.Int64 => ValueKind.Int64,
                SerializedPropertyType.Float when property.numericType == SerializedPropertyNumericType.Float => ValueKind.Float,
                SerializedPropertyType.Float when property.numericType == SerializedPropertyNumericType.Double => ValueKind.Double,
                _ => ValueKind.Unsupported
            };
        }

        private static string Value((SerializedProperty Property, ValueKind Kind) value) => value.Kind switch
        {
            ValueKind.Int32 => value.Property.intValue.ToString(Culture),
            ValueKind.Int64 => value.Property.longValue.ToString(Culture),
            ValueKind.Float => value.Property.floatValue.ToString("R", Culture),
            ValueKind.Double => value.Property.doubleValue.ToString("R", Culture),
            ValueKind.Boolean => value.Property.boolValue ? "true" : "false",
            ValueKind.String => value.Property.stringValue,
            _ => throw new InvalidOperationException("字段格式不受支持。")
        };

        private static string Normalize(ValueKind kind, string text)
        {
            switch (kind)
            {
                case ValueKind.String: return text;
                case ValueKind.Boolean when bool.TryParse(text, out bool flag): return flag ? "true" : "false";
                case ValueKind.Int32 when int.TryParse(text, NumberStyles.Integer, Culture, out int integer):
                    return integer.ToString(Culture);
                case ValueKind.Int64 when long.TryParse(text, NumberStyles.Integer, Culture, out long whole):
                    return whole.ToString(Culture);
                case ValueKind.Float when float.TryParse(text, NumberStyles.Float, Culture, out float number) && float.IsFinite(number):
                    return number.ToString("R", Culture);
                case ValueKind.Double when double.TryParse(text, NumberStyles.Float, Culture, out double precise) && double.IsFinite(precise):
                    return precise.ToString("R", Culture);
                default:
                    throw new InvalidOperationException("数值格式不符合字段类型。布尔值使用 true 或 false。");
            }
        }

        private static void Set((SerializedProperty Property, ValueKind Kind) value, string text)
        {
            switch (value.Kind)
            {
                case ValueKind.String: value.Property.stringValue = text; break;
                case ValueKind.Boolean: value.Property.boolValue = bool.Parse(text); break;
                case ValueKind.Int32: value.Property.intValue = int.Parse(text, Culture); break;
                case ValueKind.Int64: value.Property.longValue = long.Parse(text, Culture); break;
                case ValueKind.Float: value.Property.floatValue = float.Parse(text, Culture); break;
                case ValueKind.Double: value.Property.doubleValue = double.Parse(text, Culture); break;
                default: throw new InvalidOperationException("字段格式不受支持。");
            }
        }

        private sealed class Target
        {
            internal readonly ScriptableObject Asset;
            internal readonly Dictionary<string, ConfigFormField> Fields;
            internal readonly HashSet<string> Paths = new(StringComparer.Ordinal);
            internal readonly List<ConfigFormChange> Changes = new();

            internal Target(ScriptableObject asset, IEnumerable<ConfigFormField> fields)
            {
                Asset = asset;
                Fields = fields.ToDictionary(field => field.Path);
            }
        }
    }
}
