using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using PackageManagerPackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace ZeroEngine.Editor.Dashboard
{
    internal static class DashboardCatalogSession
    {
        private static DashboardCatalog _catalog;
        static DashboardCatalogSession() => UnityEditor.PackageManager.Events.registeredPackages += _ => Invalidate();
        internal static bool TryGet(out DashboardCatalog catalog) => (catalog = _catalog) != null;
        internal static void Store(DashboardCatalog catalog) => _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        internal static void Invalidate() => _catalog = null;
    }

    internal static class DashboardCatalogDiscovery
    {
        internal const string DescriptorFileName = "ZeroEngineDashboardModule.json";
        private static readonly Regex ManifestDependencyPattern = new("\\\"(?<name>com\\.zerogamestudio\\.[^\\\"]+)\\\"\\s*:\\s*\\\"(?<value>[^\\\"]+)\\\"", RegexOptions.Compiled);

        internal static DashboardCatalog Discover()
        {
            var registered = (PackageManagerPackageInfo.GetAllRegisteredPackages() ?? Array.Empty<PackageManagerPackageInfo>())
                .Where(p => p != null && !string.IsNullOrEmpty(p.name)).ToArray();
            var requested = ReadRequestedPackageIds();
            var installed = registered.Select(p => new DashboardInstalledPackage(
                p.name, p.version, p.resolvedPath, p.displayName,
                requested.TryGetValue(p.name, out string pid) ? pid : p.packageId ?? string.Empty,
                p.isDirectDependency || requested.ContainsKey(p.name),
                (p.dependencies ?? Array.Empty<UnityEditor.PackageManager.DependencyInfo>())
                    .Where(d => !string.IsNullOrEmpty(d.name)).Select(d => d.name).ToArray())).ToArray();

            var sources = new List<DashboardDescriptorSource>();
            foreach (var p in registered.OrderBy(x => x.name, StringComparer.Ordinal))
            {
                string path = Path.Combine(p.resolvedPath, "Editor", DescriptorFileName);
                if (File.Exists(path)) sources.Add(ReadSource(DashboardSourceKind.Package, path, p.resolvedPath, p.name, p.version));
            }
            string projectRoot = Path.GetDirectoryName(Application.dataPath);
            foreach (string assetPath in FindProjectDescriptorPaths())
            {
                string full = Path.GetFullPath(assetPath);
                sources.Add(ReadSource(DashboardSourceKind.Project, full, Path.GetDirectoryName(full), string.Empty, string.Empty, projectRoot));
            }
            return DashboardCatalogBuilder.Build(sources, installed);
        }

        private static IReadOnlyDictionary<string, string> ReadRequestedPackageIds()
        {
            try
            {
                var dir = Directory.GetParent(Application.dataPath);
                return dir == null ? new Dictionary<string, string>(StringComparer.Ordinal)
                    : ParseRequestedPackageIds(File.ReadAllText(Path.Combine(dir.FullName, "Packages", "manifest.json"), Encoding.UTF8));
            }
            catch (Exception) { return new Dictionary<string, string>(StringComparer.Ordinal); }
        }

        internal static IReadOnlyDictionary<string, string> ParseRequestedPackageIds(string manifest)
        {
            var ids = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in ManifestDependencyPattern.Matches(manifest ?? string.Empty))
            {
                string n = m.Groups["name"].Value, v = m.Groups["value"].Value;
                if (!string.IsNullOrWhiteSpace(n) && !string.IsNullOrWhiteSpace(v)) ids[n] = v;
            }
            return ids;
        }

        private static DashboardDescriptorSource ReadSource(DashboardSourceKind kind, string path, string root, string pkg, string ver, string projRoot = null)
        {
            try { return new(kind, path, root, pkg, ver, File.ReadAllText(path, Encoding.UTF8), projectRootPath: projRoot); }
            catch (Exception ex) { return new(kind, path, root, pkg, ver, null, ex.Message, projRoot); }
        }

        private static IReadOnlyList<string> FindProjectDescriptorPaths()
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string guid in AssetDatabase.FindAssets(Path.GetFileNameWithoutExtension(DescriptorFileName)))
            {
                string p = AssetDatabase.GUIDToAssetPath(guid);
                if (!string.IsNullOrEmpty(p) && p.StartsWith("Assets/", StringComparison.Ordinal) &&
                    p.IndexOf("/Editor/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    string.Equals(Path.GetFileName(p), DescriptorFileName, StringComparison.Ordinal))
                    paths.Add(p);
            }
            return paths.OrderBy(p => p, StringComparer.Ordinal).ToArray();
        }
    }
}
