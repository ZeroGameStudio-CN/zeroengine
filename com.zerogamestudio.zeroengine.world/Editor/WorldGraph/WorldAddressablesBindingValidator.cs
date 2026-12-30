using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using ZeroEngine.World.Authoring;

namespace ZeroEngine.World.Editor.WorldGraph
{
    public static class WorldAddressablesBindingValidator
    {
        public static IReadOnlyList<AreaAuthoringIssue> Validate(WorldGraphGraduationProfile profile)
        {
            if (profile == null) return Array.Empty<AreaAuthoringIssue>();
            var issues = new List<AreaAuthoringIssue>();
            var groupTexts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var g in profile.AddressablesGroups) ValidateGroup(g, groupTexts, issues);
            foreach (var b in profile.AddressableAssets) ValidateAsset(b, groupTexts, issues);
            foreach (var b in profile.AddressableAssets.Where(x => !string.IsNullOrWhiteSpace(x.Address)))
            {
                int count = groupTexts.Values.Sum(t => CountAddress(t, b.Address));
                if (count != 1)
                    issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_ADDRESS_NOT_UNIQUE",
                        $"Addressables address {b.Address} must be unique across validated groups; found {count} entries.", b.GroupAssetPath, b.Address));
            }
            return issues;
        }

        private static void ValidateGroup(WorldAddressablesGroupContract g, IDictionary<string, string> texts, ICollection<AreaAuthoringIssue> issues)
        {
            if (string.IsNullOrWhiteSpace(g.GroupAssetPath) || !File.Exists(g.GroupAssetPath))
            { issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_GROUP_MISSING", $"Addressables group is missing: {g.GroupName}.", g.GroupAssetPath, g.GroupName)); return; }
            var text = File.ReadAllText(g.GroupAssetPath);
            texts[g.GroupAssetPath] = text;
            foreach (var sp in g.RequiredSchemaAssetPaths)
            {
                if (string.IsNullOrWhiteSpace(sp) || !File.Exists(sp))
                { issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_GROUP_SCHEMA_MISSING", $"Addressables group {g.GroupName} is missing required schema asset {sp}.", g.GroupAssetPath, g.GroupName)); continue; }
                var guid = ReadMetaGuid(sp + ".meta");
                if (string.IsNullOrWhiteSpace(guid) || !text.Contains("guid: " + guid))
                    issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_GROUP_SCHEMA_UNBOUND", $"Addressables group {g.GroupName} must reference schema asset {sp}.", g.GroupAssetPath, sp));
            }
        }

        private static void ValidateAsset(WorldAddressableAssetContract b, IReadOnlyDictionary<string, string> texts, ICollection<AreaAuthoringIssue> issues)
        {
            var guid = string.IsNullOrWhiteSpace(b.AssetPath) ? string.Empty : AssetDatabase.AssetPathToGUID(b.AssetPath);
            if (string.IsNullOrWhiteSpace(guid))
            { issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_ASSET_GUID_MISSING", $"Addressable asset guid is missing for {b.Address}: {b.AssetPath}.", b.AssetPath, b.Address)); return; }
            var assetType = AssetDatabase.GetMainAssetTypeAtPath(b.AssetPath);
            if (b.ExpectedAssetType != null && (assetType == null || !b.ExpectedAssetType.IsAssignableFrom(assetType)))
            { issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_ASSET_TYPE_INVALID", $"Addressable asset {b.Address} must reference {b.ExpectedAssetType.Name}, but found {assetType?.Name ?? "missing"}.", b.AssetPath, b.Address)); return; }
            if (string.IsNullOrWhiteSpace(b.GroupAssetPath) || !texts.TryGetValue(b.GroupAssetPath, out var groupText))
            { issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_BINDING_GROUP_UNKNOWN", $"Addressables binding group is not available for {b.Address}: {b.GroupName}.", b.GroupAssetPath, b.Address)); return; }
            if (!groupText.Contains(guid))
                issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_ENTRY_MISSING", $"Addressables group {b.GroupName} must contain asset {b.AssetPath}.", b.GroupAssetPath, b.Address));
            if (CountAddress(groupText, b.Address) == 0)
                issues.Add(WorldGraphGraduationRunner.Error("WORLD_ADDRESSABLES_ENTRY_ADDRESS_MISMATCH", $"Addressables group {b.GroupName} must bind {b.AssetPath} to address {b.Address}.", b.GroupAssetPath, b.Address));
        }

        private static int CountAddress(string text, string addr)
        {
            if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(addr)) return 0;
            int count = 0; var marker = "m_Address: " + addr;
            for (int i = text.IndexOf(marker, StringComparison.Ordinal); i >= 0; i = text.IndexOf(marker, i + marker.Length, StringComparison.Ordinal)) count++;
            return count;
        }

        private static string ReadMetaGuid(string metaPath)
        {
            if (string.IsNullOrWhiteSpace(metaPath) || !File.Exists(metaPath)) return string.Empty;
            foreach (var line in File.ReadLines(metaPath))
                if (line.TrimStart().StartsWith("guid:", StringComparison.Ordinal))
                    return line[(line.IndexOf("guid:", StringComparison.Ordinal) + 5)..].Trim();
            return string.Empty;
        }
    }
}
