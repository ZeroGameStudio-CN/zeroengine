using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ZeroEngine.Inspector
{
    internal static class ConfigFormFieldQuery
    {
        internal static string[] Terms(string query) =>
            (query ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

        internal static bool Matches(string[] terms, params string[] labels)
        {
            foreach (string term in terms)
            {
                bool matched = false;
                foreach (string label in labels)
                {
                    if (string.IsNullOrEmpty(label) || label.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                        continue;
                    matched = true;
                    break;
                }
                if (!matched) return false;
            }
            return true;
        }
    }

    internal readonly struct ConfigFormField
    {
        internal string Path { get; }
        internal string Label { get; }
        internal string Signature { get; }

        internal ConfigFormField(string path, string label, string signature)
        {
            Path = path;
            Label = label;
            Signature = signature;
        }
    }

    internal sealed class ConfigFormResolution
    {
        // 原生字段的唯一路径索引；存在于索引中不等于已编排。
        internal IReadOnlyDictionary<string, ConfigFormField> Fields { get; }
        internal IReadOnlyList<ConfigFormField> Unassigned { get; }
        internal IReadOnlyList<string> Issues { get; }
        internal bool CanEdit { get; }

        internal ConfigFormResolution(
            Dictionary<string, ConfigFormField> fields,
            List<ConfigFormField> unassigned,
            List<string> issues)
        {
            Fields = new ReadOnlyDictionary<string, ConfigFormField>(fields);
            Unassigned = unassigned.AsReadOnly();
            Issues = issues.AsReadOnly();
            CanEdit = issues.Count == 0;
        }
    }

    internal static class ConfigFormLayoutResolver
    {
        internal static ConfigFormResolution Resolve(
            IReadOnlyList<ConfigFormField> fields,
            IReadOnlyList<ConfigFormGroup> groups)
        {
            return new Scan().Run(fields, groups);
        }

        private sealed class Scan
        {
            private readonly Dictionary<string, ConfigFormField> byPath =
                new Dictionary<string, ConfigFormField>(StringComparer.Ordinal);
            private readonly HashSet<string> ambiguousPaths =
                new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> templatePaths =
                new HashSet<string>(StringComparer.Ordinal);
            private readonly HashSet<string> assigned =
                new HashSet<string>(StringComparer.Ordinal);
            private readonly List<string> issues = new List<string>();

            internal ConfigFormResolution Run(
                IReadOnlyList<ConfigFormField> fields,
                IReadOnlyList<ConfigFormGroup> groups)
            {
                if (fields == null)
                {
                    issues.Add("缺少原生字段列表");
                    fields = Array.Empty<ConfigFormField>();
                }

                for (int i = 0; i < fields.Count; i++)
                    IndexField(fields[i], i);

                if (groups != null)
                {
                    for (int i = 0; i < groups.Count; i++)
                        CheckGroup(groups[i], i);
                }

                var unassigned = new List<ConfigFormField>();
                foreach (var field in fields)
                    if (!string.IsNullOrWhiteSpace(field.Path) && byPath.ContainsKey(field.Path) && !assigned.Contains(field.Path))
                        unassigned.Add(field);

                return new ConfigFormResolution(byPath, unassigned, issues);
            }

            private void IndexField(ConfigFormField field, int index)
            {
                string path = field.Path;
                if (string.IsNullOrWhiteSpace(path))
                {
                    issues.Add($"原生字段[{index}]路径为空");
                    return;
                }

                if (ambiguousPaths.Contains(path))
                    return;

                if (byPath.ContainsKey(path))
                {
                    byPath.Remove(path);
                    ambiguousPaths.Add(path);
                    issues.Add($"原生字段路径重复：{path}");
                    return;
                }

                byPath.Add(path, field);
                if (string.IsNullOrEmpty(field.Signature))
                    issues.Add($"原生字段缺少类型签名：{path}");
            }

            private void CheckGroup(ConfigFormGroup group, int index)
            {
                if (group == null)
                {
                    issues.Add($"分组[{index}]为空");
                    return;
                }

                if (group.fields == null)
                    return;

                for (int i = 0; i < group.fields.Count; i++)
                    CheckSlot(group.fields[i], index, i);
            }

            private void CheckSlot(ConfigFormSlot slot, int groupIndex, int slotIndex)
            {
                if (slot == null)
                {
                    issues.Add($"分组[{groupIndex}]槽[{slotIndex}]为空");
                    return;
                }

                string path = slot.path;
                if (string.IsNullOrWhiteSpace(path))
                {
                    issues.Add($"分组[{groupIndex}]槽[{slotIndex}]路径为空");
                    return;
                }

                // 按路径判重，不按签名判重；后出现的槽可使前一次匹配失效。
                bool first = templatePaths.Add(path);
                if (!first)
                {
                    assigned.Remove(path);
                    issues.Add($"模板字段重复：{path}");
                }

                if (ambiguousPaths.Contains(path))
                    return;

                if (!byPath.TryGetValue(path, out var field))
                    issues.Add($"字段丢失：{path}");
                else if (!string.Equals(slot.signature, field.Signature, StringComparison.Ordinal))
                    issues.Add($"字段类型变化：{path}");
                else if (first && !string.IsNullOrEmpty(field.Signature))
                    assigned.Add(path);
            }
        }
    }
}
