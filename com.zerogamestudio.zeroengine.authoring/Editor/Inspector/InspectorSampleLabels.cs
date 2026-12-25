using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Inspector
{
    internal sealed class InspectorSampleLabels
    {
        private readonly Dictionary<ScriptableObject, string> names = new();

        internal InspectorSampleLabels(IEnumerable<ScriptableObject> samples)
        {
            var assets = (samples ?? Array.Empty<ScriptableObject>()).Where(a => a).Distinct().ToArray();
            int cut = SharedStem(assets);
            foreach (var asset in assets)
            {
                string title = InspectorAssetPresentation.Caption(asset).Title?.Trim();
                string id = asset.name;
                string suffix = cut > 0 ? id.Substring(cut) : "";
                if (string.IsNullOrEmpty(title))
                    names[asset] = id;
                else
                    names[asset] = suffix.Length > 0 && !title.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                        ? title + " · " + suffix : title;
            }
            foreach (var collision in assets.GroupBy(a => names[a], StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToArray())
            {
                var peers = collision.ToArray();
                foreach (var asset in peers) names[asset] = Qualifier(asset, peers) + " · " + collision.Key;
            }
        }

        internal string Name(ScriptableObject asset)
        {
            if (!asset) return "资源已移除";
            return names.TryGetValue(asset, out var name) ? name : asset.name;
        }

        // Split only at a separator shared by the entire set. Preserve single names and names with no shared stem.
        private static int SharedStem(ScriptableObject[] assets)
        {
            if (assets.Length < 2) return 0;
            string first = assets[0].name;
            int end = first.Length;
            foreach (var asset in assets)
            {
                string other = asset.name;
                int i = 0, max = Math.Min(end, other.Length);
                while (i < max && first[i] == other[i]) i++;
                end = i;
            }
            if (end == 0 || assets.All(a => a.name == first)) return 0;
            for (int i = end - 1; i > 0; i--)
                if ((first[i] == '_' || first[i] == '-' || first[i] == ' ') && assets.All(a => a.name.Length > i + 1)) return i + 1;
            return 0;
        }

        private static string Qualifier(ScriptableObject asset, ScriptableObject[] group)
        {
            string path = AssetDatabase.GetAssetPath(asset);
            var others = group.Where(a => a != asset).Select(AssetDatabase.GetAssetPath).ToArray();
            var distinct = others.Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)).ToArray();
            var segments = path.Split('/');
            string suffix = segments[segments.Length - 1];
            for (int i = segments.Length - 2; i >= 0 && distinct.Any(p => ("/" + p).EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase)); i--)
                suffix = segments[i] + "/" + suffix;
            if (suffix.Contains("/") && distinct.All(p => string.Equals(Path.GetFileName(p), segments[segments.Length - 1], StringComparison.OrdinalIgnoreCase)))
                suffix = suffix.Substring(0, suffix.LastIndexOf('/'));
            else if (suffix.EndsWith(Path.GetExtension(path), StringComparison.OrdinalIgnoreCase))
                suffix = Path.ChangeExtension(suffix, null);
            if (others.Length != distinct.Length)
            {
                string id = AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId)
                    ? localId.ToString() : (Array.IndexOf(group, asset) + 1).ToString();
                return distinct.Length > 0 ? suffix + " #" + id : "#" + id;
            }
            return suffix;
        }
    }
}
