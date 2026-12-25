using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal static class ConfigFormSuggestedLayout
    {
        internal static Func<FieldInfo,string> ExtraGroup;
        internal static Func<FieldInfo,string> ExtraLabel;

        internal static void Fill(ConfigFormLayout layout, SerializedObject sample) =>
            layout.groups = Build(sample, ConfigFormLayout.ReadFields(sample));

        internal static List<ConfigFormGroup> Build(SerializedObject sample, IReadOnlyList<ConfigFormField> fields)
        {
            var result = new List<ConfigFormGroup>();
            var groups = new Dictionary<string, ConfigFormGroup>(StringComparer.Ordinal);
            var authored = new HashSet<ConfigFormGroup>();
            var pins = new List<ConfigFormSlot>(2);
            ConfigFormSlot artwork = null, category = null;
            int artRank = 0;
            string header = null;
            Type declaring = null;
            bool asset = sample.targetObject is ScriptableObject;
            foreach (var entry in fields)
            {
                using var property = sample.FindProperty(entry.Path);
                if (property == null) continue;
                var member = FindField(sample.targetObject.GetType(), entry.Path);
                if (member?.DeclaringType != declaring)
                {
                    declaring = member?.DeclaringType;
                    header = null;
                }
                // Unity headers introduce a run of sibling fields, not just the decorated field.
                var nextHeader = member?.GetCustomAttributes<HeaderAttribute>().LastOrDefault()?.header;
                if (!string.IsNullOrWhiteSpace(nextHeader)) header = nextHeader.Trim();
                string odinGroup = Literal(ExtraGroup?.Invoke(member));
                string name = odinGroup?.Replace("/", " ／ ") ?? header ?? (fields.Count <= 4 ? "参数" : Category(property));
                if (!groups.TryGetValue(name, out var group))
                {
                    groups[name] = group = new ConfigFormGroup { label = name };
                    result.Add(group);
                }
                if (header != null || odinGroup != null) authored.Add(group);
                var slot = new ConfigFormSlot { label = Literal(ExtraLabel?.Invoke(member)) };
                slot.Bind(entry);
                group.fields.Add(slot);
                if (!asset) continue;
                int rank = ArtworkRank(member, property);
                if (rank > artRank) { artRank = rank; artwork = slot; }
                if (category == null && property.propertyType == SerializedPropertyType.Enum) category = slot;
                if (pins.Count < 2 && property.propertyType is SerializedPropertyType.Float or SerializedPropertyType.Integer &&
                    !Administrative(entry.Path))
                    pins.Add(slot);
            }
            if (artwork != null) artwork.pinned = true;
            if (asset && (fields.Count > 3 || artwork != null))
            {
                foreach (var slot in pins) slot.pinned = true;
                if (artwork != null && category != null) category.pinned = true;
            }
            var ranked = new Queue<ConfigFormGroup>(result.Where(g => !authored.Contains(g)).OrderBy(g => SectionOrder(g.label)));
            for (int index = 0; index < result.Count; index++)
                if (!authored.Contains(result[index])) result[index] = ranked.Dequeue();
            return result;
        }

        private static bool Administrative(string path)
        {
            string name = ConfigFormLayout.MemberName(path).TrimStart('_');
            return name.Equals("id", StringComparison.OrdinalIgnoreCase) || name.EndsWith("ID", StringComparison.Ordinal) ||
                name.EndsWith("Id", StringComparison.Ordinal) || name.EndsWith("Priority", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("Index", StringComparison.OrdinalIgnoreCase) || name.StartsWith("debug", StringComparison.OrdinalIgnoreCase);
        }

        private static int SectionOrder(string name) => name switch
        {
            "标识与说明" => 0, "分类与模式" => 1, "数值参数" => 2, "行为开关" => 3,
            "表现参数" => 4, "资源引用" => 5, "列表与结构" => 6, _ => 7
        };

        private static int ArtworkRank(FieldInfo member, SerializedProperty property)
        {
            if (property.propertyType != SerializedPropertyType.ObjectReference) return 0;
            if (member?.FieldType != typeof(Sprite) && member?.FieldType != typeof(Texture2D)) return 0;
            var name = member.Name;
            return name.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("portrait", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : 1;
        }

        private static string Literal(string title) => string.IsNullOrWhiteSpace(title) ||
            title[0] == '$' || title[0] == '@' ? null : title.Trim();

        internal static FieldInfo FindField(Type type, string path)
        {
            for (; type != null; type = type.BaseType)
            {
                var field = type.GetField(path, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (field != null) return field;
            }
            return null;
        }

        private static string Category(SerializedProperty property)
        {
            if (property.isArray && property.propertyType != SerializedPropertyType.String) return "列表与结构";
            return property.propertyType switch
            {
                SerializedPropertyType.ObjectReference => "资源引用",
                SerializedPropertyType.Generic or SerializedPropertyType.ManagedReference => "列表与结构",
                SerializedPropertyType.String => "标识与说明",
                SerializedPropertyType.Enum => "分类与模式",
                SerializedPropertyType.Boolean => "行为开关",
                SerializedPropertyType.Color or SerializedPropertyType.Gradient or SerializedPropertyType.AnimationCurve => "表现参数",
                _ => "数值参数"
            };
        }
    }
}
