using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Localization.Editor
{
    public readonly struct LocalizationCompileResult
    {
        public LocalizationCompileResult(int compiledTables, int createdAssets, int missingSources, int missingTargets)
        { CompiledTables = compiledTables; CreatedAssets = createdAssets; MissingSources = missingSources; MissingTargets = missingTargets; }
        public int CompiledTables { get; }
        public int CreatedAssets { get; }
        public int MissingSources { get; }
        public int MissingTargets { get; }
        public bool Succeeded => MissingSources == 0 && MissingTargets == 0;
    }

    /// <summary>One-way CSV->Asset compiler, untracked-table detector, and incremental translator CSV export/merge engine.</summary>
    public static class LocalizationTableCompiler
    {
        public static LocalizationCompileResult CompileAll(LocalizationProjectManifestAsset manifest, string projectRootPath = null, bool createMissingAssets = false, bool syncCatalogAsset = false)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            string root = LocalizationProjectManifestAsset.ResolveProjectRoot(projectRootPath);
            var headerMap = manifest.BuildHeaderLocaleMap();
            int compiled = 0, created = 0, missingSrc = 0, missingDst = 0;
            var compiledAssets = new List<LocalizationTableAsset>();

            foreach (var b in manifest.ResolveAllTableBindings(root))
            {
                string src = LocalizationProjectManifestAsset.ResolveFullPath(root, b.SourceCsvPath);
                if (string.IsNullOrEmpty(src) || !File.Exists(src)) { missingSrc++; continue; }
                var dst = b.TargetAsset ?? (createMissingAssets ? TryCreateTargetAsset(manifest, b.TableId, root) : null);
                if (b.TargetAsset == null && dst != null) created++;
                if (dst == null) { missingDst++; continue; }

                string csv = File.ReadAllText(src, Encoding.UTF8);
                dst.ReplaceFromSnapshot(b.TableId, LocalizationCsvCodec.ParseTable(b.TableId, csv, headerMap), "en-US", Sha256(csv));
                EditorUtility.SetDirty(dst);
                compiledAssets.Add(dst);
                compiled++;
            }
            if (syncCatalogAsset && manifest.CatalogAsset != null && compiledAssets.Count > 0)
            {
                manifest.CatalogAsset.Configure(manifest.ReferenceLocale, new List<string>(manifest.ReleaseLocales).ToArray(), compiledAssets.ToArray());
                EditorUtility.SetDirty(manifest.CatalogAsset);
            }
            if (compiled > 0 || created > 0) AssetDatabase.SaveAssets();
            return new LocalizationCompileResult(compiled, created, missingSrc, missingDst);
        }

        public static ILocalizationCatalog BuildSourceCatalog(LocalizationProjectManifestAsset manifest, string projectRootPath = null)
        {
            if (manifest == null) return new InMemoryLocalizationCatalog(Array.Empty<ILocalizationTableSnapshot>());
            string root = LocalizationProjectManifestAsset.ResolveProjectRoot(projectRootPath);
            var headerMap = manifest.BuildHeaderLocaleMap();
            var tables = new List<ILocalizationTableSnapshot>();
            foreach (var b in manifest.ResolveAllTableBindings(root))
            {
                string src = LocalizationProjectManifestAsset.ResolveFullPath(root, b.SourceCsvPath);
                if (!string.IsNullOrEmpty(src) && File.Exists(src))
                    tables.Add(LocalizationCsvCodec.ParseTable(b.TableId, File.ReadAllText(src, Encoding.UTF8), headerMap));
            }
            return new InMemoryLocalizationCatalog(tables, manifest.ReleaseLocales, manifest.ReferenceLocale);
        }

        public static ILocalizationCatalog BuildRuntimeCatalog(LocalizationProjectManifestAsset manifest, IEnumerable<ILocalizationTableAdapter> extraAdapters = null, string projectRootPath = null)
        {
            var tables = new List<ILocalizationTableSnapshot>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (manifest?.CatalogAsset != null)
                foreach (var id in manifest.CatalogAsset.TableIds)
                    if (manifest.CatalogAsset.TryGetTable(id, out var t) && seen.Add(id)) tables.Add(t);
            if (manifest != null)
                foreach (var b in manifest.ResolveAllTableBindings(projectRootPath))
                    if (b.TargetAsset != null && seen.Add(b.TargetAsset.TableId)) tables.Add(b.TargetAsset);
            if (extraAdapters != null)
                foreach (var a in extraAdapters)
                    if (a != null) foreach (var t in a.EnumerateTables()) if (t != null && !string.IsNullOrEmpty(t.TableId) && seen.Add(t.TableId)) tables.Add(t);
            return new InMemoryLocalizationCatalog(tables, manifest?.ReleaseLocales, manifest?.ReferenceLocale ?? "zh-CN");
        }

        public static void FindUntrackedTables(LocalizationProjectManifestAsset manifest, string projectRootPath, out List<string> untrackedSources, out List<string> untrackedAssets)
        {
            untrackedSources = new List<string>(); untrackedAssets = new List<string>();
            if (manifest == null) return;
            string root = LocalizationProjectManifestAsset.ResolveProjectRoot(projectRootPath);
            var trackedCsv = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var trackedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in manifest.ResolveAllTableBindings(root))
            {
                trackedIds.Add(b.TableId);
                string f = LocalizationProjectManifestAsset.ResolveFullPath(root, b.SourceCsvPath);
                if (!string.IsNullOrEmpty(f)) trackedCsv.Add(f);
            }
            if (!string.IsNullOrWhiteSpace(manifest.GlossaryCsvPath)) trackedCsv.Add(LocalizationProjectManifestAsset.ResolveFullPath(root, manifest.GlossaryCsvPath));

            foreach (var dirRel in manifest.AuditScanSourceDirectories)
            {
                string dir = LocalizationProjectManifestAsset.ResolveFullPath(root, dirRel);
                if (!Directory.Exists(dir)) continue;
                foreach (var csv in Directory.EnumerateFiles(dir, "*.csv", SearchOption.AllDirectories))
                    if (!trackedCsv.Contains(Path.GetFullPath(csv))) untrackedSources.Add(RelPath(root, Path.GetFullPath(csv)));
            }
            foreach (var dir in manifest.AuditScanAssetDirectories)
            {
                if (string.IsNullOrWhiteSpace(dir) || !AssetDatabase.IsValidFolder(dir)) continue;
                foreach (var guid in AssetDatabase.FindAssets("t:LocalizationTableAsset", new[] { dir }))
                {
                    string p = AssetDatabase.GUIDToAssetPath(guid);
                    var a = AssetDatabase.LoadAssetAtPath<LocalizationTableAsset>(p);
                    if (a != null && !trackedIds.Contains(a.TableId)) untrackedAssets.Add(p);
                }
            }
        }

        /// <summary>Exports only missing/empty entries for <paramref name="targetLocale"/> into a translator handoff CSV.</summary>
        public static string ExportDeltaCsvForLocale(LocalizationProjectManifestAsset manifest, string targetLocale, string outputCsvPath = null, bool includeExisting = false, string onlyTableId = null, string projectRootPath = null)
        {
            var srcCat = BuildSourceCatalog(manifest, projectRootPath);
            string csv = LocalizationSyncCodec.ExportDeltaCsv(srcCat, targetLocale, manifest.ReferenceLocale, includeExisting, onlyTableId);
            if (!string.IsNullOrWhiteSpace(outputCsvPath))
            {
                string dir = Path.GetDirectoryName(outputCsvPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(outputCsvPath, csv, new UTF8Encoding(true));
            }
            return csv;
        }

        /// <summary>Safely merges translated delta CSV back into matching source CSV files for <paramref name="targetLocale"/> only, preserving original header aliases and UTF-8 BOM.</summary>
        public static LocalizationMergeResult MergeDeltaCsvIntoSources(LocalizationProjectManifestAsset manifest, string targetLocale, string deltaCsvText, string projectRootPath = null)
        {
            string root = LocalizationProjectManifestAsset.ResolveProjectRoot(projectRootPath);
            var headerMap = manifest.BuildHeaderLocaleMap();
            int updated = 0, added = 0, skipped = 0;
            var warnings = new List<string>();

            foreach (var b in manifest.ResolveAllTableBindings(root))
            {
                string srcPath = LocalizationProjectManifestAsset.ResolveFullPath(root, b.SourceCsvPath);
                if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) continue;
                byte[] rawBytes = File.ReadAllBytes(srcPath);
                bool hasBom = rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF;
                string rawCsv = Encoding.UTF8.GetString(rawBytes, hasBom ? 3 : 0, rawBytes.Length - (hasBom ? 3 : 0));
                var rawRows = LocalizationCsvCodec.ParseRows(rawCsv);
                var origHeader = rawRows.Count > 0 ? rawRows[0] : Array.Empty<string>();
                string keyColHeader = origHeader.Length > 0 && !string.IsNullOrWhiteSpace(origHeader[0]) ? origHeader[0].Trim() : "Field";

                var table = LocalizationCsvCodec.ParseTable(b.TableId, rawCsv, headerMap);
                var merged = LocalizationSyncCodec.MergeDeltaCsv(table, deltaCsvText, targetLocale, out var res, allowNewKeys: false, referenceLocale: manifest.ReferenceLocale, requireExplicitTableId: true);
                updated += res.UpdatedCells; added += res.AddedKeys; skipped += res.SkippedEmpty;
                warnings.AddRange(res.Warnings);
                if (res.UpdatedCells > 0 || res.AddedKeys > 0)
                {
                    // Preserve original header labels (e.g. "Default" instead of rewriting to "zh-CN") to prevent duplicate-column drift.
                    string serialized = SerializePreservingHeaders(merged, origHeader, headerMap, keyColHeader);
                    File.WriteAllText(srcPath, serialized, new UTF8Encoding(hasBom));
                }
            }
            return new LocalizationMergeResult(updated, added, skipped, warnings);
        }

        private static string SerializePreservingHeaders(ILocalizationTableSnapshot table, string[] origHeader, IReadOnlyDictionary<string, string> headerMap, string keyColHeader)
        {
            var rawToNorm = new List<(string Raw, string Norm)>();
            var seenNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string notesColRaw = null;
            for (int c = 1; c < origHeader.Length; c++)
            {
                string raw = (origHeader[c] ?? "").Trim();
                if (raw.Length == 0) continue;
                if (raw.Equals("Notes", StringComparison.OrdinalIgnoreCase) || raw.Equals("Comment", StringComparison.OrdinalIgnoreCase))
                {
                    notesColRaw = raw;
                    continue;
                }
                string norm = (headerMap != null && headerMap.TryGetValue(raw, out string ov)) ? ov : (LocaleRegistry.Default.TryGetProfile(raw, out var p) ? p.CanonicalCode : LocaleId.Normalize(raw));
                if (norm.Length > 0 && seenNorm.Add(norm)) rawToNorm.Add((raw, norm));
            }
            foreach (var loc in table.Locales)
                if (seenNorm.Add(loc)) rawToNorm.Add((loc, loc));

            var mem = table as InMemoryLocalizationTable;
            var rows = new List<IReadOnlyList<string>>(table.Keys.Count + 1);
            var hdr = new List<string>(rawToNorm.Count + 2) { keyColHeader };
            for (int i = 0; i < rawToNorm.Count; i++) hdr.Add(rawToNorm[i].Raw);
            if (notesColRaw != null) hdr.Add(notesColRaw);
            rows.Add(hdr);
            foreach (var k in table.Keys)
            {
                var r = new List<string>(hdr.Count) { k };
                for (int i = 0; i < rawToNorm.Count; i++) r.Add(table.TryGetExact(k, rawToNorm[i].Norm, out string v) ? (v ?? "") : "");
                if (notesColRaw != null) r.Add(mem != null && mem.TryGetRecord(k, out var rec) ? (rec.Notes ?? "") : "");
                rows.Add(r);
            }
            return LocalizationCsvCodec.SerializeRows(rows);
        }

        /// <summary>Returns true when a file or Unity asset already exists at <paramref name="unityAssetPath"/> and is not a <see cref="LocalizationTableAsset"/>.</summary>
        public static bool IsForeignAssetAtPath(string unityAssetPath, string projectRootPath = null)
        {
            if (string.IsNullOrWhiteSpace(unityAssetPath)) return false;
            if (AssetDatabase.LoadAssetAtPath<LocalizationTableAsset>(unityAssetPath) != null) return false;
            if (AssetDatabase.GetMainAssetTypeAtPath(unityAssetPath) != null) return true;
            string root = LocalizationProjectManifestAsset.ResolveProjectRoot(projectRootPath);
            string fullPath = LocalizationProjectManifestAsset.ResolveFullPath(root, unityAssetPath);
            return !string.IsNullOrEmpty(fullPath) && File.Exists(fullPath);
        }

        private static LocalizationTableAsset TryCreateTargetAsset(LocalizationProjectManifestAsset manifest, string tableId, string root)
        {
            foreach (var f in manifest.DiscoveryFolders)
            {
                string dir = (f.TargetAssetDirectory ?? "").Trim().Replace('\\', '/').TrimEnd('/');
                if (!dir.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) && !dir.Equals("Assets", StringComparison.OrdinalIgnoreCase)) continue;
                string path = dir + "/" + tableId + ".asset";
                var existing = AssetDatabase.LoadAssetAtPath<LocalizationTableAsset>(path);
                if (existing != null) return existing;
                // Fail closed: NEVER overwrite an existing non-LocalizationTableAsset (e.g. Pixel Crushers TextTable).
                if (IsForeignAssetAtPath(path, root))
                {
                    var existingType = AssetDatabase.GetMainAssetTypeAtPath(path);
                    Debug.LogError($"[ZeroEngine.Localization] Refusing to overwrite existing foreign asset '{path}' ({existingType?.FullName ?? "file on disk"}) with LocalizationTableAsset.");
                    return null;
                }
                EnsureFolder(dir);
                var created = ScriptableObject.CreateInstance<LocalizationTableAsset>();
                AssetDatabase.CreateAsset(created, path);
                return created;
            }
            return null;
        }

        private static void EnsureFolder(string dir)
        {
            if (AssetDatabase.IsValidFolder(dir)) return;
            string[] parts = dir.Split('/');
            string cur = parts[0];
            for (int i = 1; i < parts.Length; i++) { string next = cur + "/" + parts[i]; if (!AssetDatabase.IsValidFolder(next)) AssetDatabase.CreateFolder(cur, parts[i]); cur = next; }
        }

        private static string RelPath(string root, string full) => full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/') : full.Replace('\\', '/');

        private static string Sha256(string s)
        {
            using var sha = SHA256.Create();
            byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
            var sb = new StringBuilder(h.Length * 2);
            for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
