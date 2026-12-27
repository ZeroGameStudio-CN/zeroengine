using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ZeroEngine.Localization.Editor
{
    [Serializable] public struct TableManifestBinding { public string TableId; public LocalizationTableRole Role; public string SourceCsvPath; public LocalizationTableAsset TargetAsset; public int MaxUiLabelChars; public double MaxUiExpansionRatio; }
    [Serializable] public struct TableDiscoveryFolder { public string SourceCsvDirectory; public string TargetAssetDirectory; public LocalizationTableRole DefaultRole; public bool Recursive; public string[] ExcludeFilePatterns; public int MaxUiLabelChars; public double MaxUiExpansionRatio; }
    [Serializable] public struct HeaderLocaleAlias { public string ColumnHeader; public string LocaleCode; }
    [Serializable] public struct AllowlistEntryData { public string GateId; public string TableId; public string KeyPattern; public string Locale; public string Reason; }

    /// <summary>Declarative project manifest supporting explicit bindings, folder auto-discovery, orphan scanning, glossary, and build gating.</summary>
    [CreateAssetMenu(fileName = "LocalizationProjectManifest", menuName = "ZeroEngine/Localization/Localization Project Manifest")]
    public sealed class LocalizationProjectManifestAsset : ScriptableObject
    {
        [Header("Locales")]
        [SerializeField] private string _referenceLocale = "zh-CN";
        [SerializeField] private string[] _releaseLocales = { "zh-CN", "zh-TW", "en-US", "ja-JP", "ko-KR", "fr-FR", "de-DE", "es-ES", "ru-RU", "pt-BR", "it-IT", "nl-NL", "pl-PL" };

        [Header("Tables & Auto-Discovery")]
        [SerializeField] private LocalizationCatalogAsset _catalogAsset;
        [SerializeField] private LocalizationGlossaryAsset _glossaryAsset;
        [SerializeField] private string _glossaryCsvPath = string.Empty;
        [SerializeField] private string _styleGuidePath = string.Empty;
        [SerializeField] private string _voiceSheetPath = string.Empty;
        [SerializeField] private TableManifestBinding[] _tables = Array.Empty<TableManifestBinding>();
        [SerializeField] private TableDiscoveryFolder[] _discoveryFolders = Array.Empty<TableDiscoveryFolder>();
        [SerializeField] private string[] _auditScanSourceDirectories = Array.Empty<string>();
        [SerializeField] private string[] _auditScanAssetDirectories = Array.Empty<string>();
        [SerializeField] private HeaderLocaleAlias[] _headerLocaleAliases = { new HeaderLocaleAlias { ColumnHeader = "Default", LocaleCode = "zh-CN" } };

        [Header("Contracts & Governance")]
        [SerializeField] private string[] _requiredKeys = Array.Empty<string>();
        [SerializeField] private string[] _sourceGovernanceRoots = Array.Empty<string>();
        [SerializeField] private AllowlistEntryData[] _allowlist = Array.Empty<AllowlistEntryData>();
        [SerializeField] private bool _blockBuildOnError = false;

        public string ReferenceLocale => LocaleId.Normalize(_referenceLocale);
        public IReadOnlyList<string> ReleaseLocales => _releaseLocales ?? Array.Empty<string>();
        public LocalizationCatalogAsset CatalogAsset => _catalogAsset;
        public LocalizationGlossaryAsset GlossaryAsset => _glossaryAsset;
        public string GlossaryCsvPath => _glossaryCsvPath ?? "";
        public string StyleGuidePath => _styleGuidePath ?? "";
        public string VoiceSheetPath => _voiceSheetPath ?? "";
        public IReadOnlyList<TableManifestBinding> Tables => _tables ?? Array.Empty<TableManifestBinding>();
        public IReadOnlyList<TableDiscoveryFolder> DiscoveryFolders => _discoveryFolders ?? Array.Empty<TableDiscoveryFolder>();
        public IReadOnlyList<string> AuditScanSourceDirectories => _auditScanSourceDirectories ?? Array.Empty<string>();
        public IReadOnlyList<string> AuditScanAssetDirectories => _auditScanAssetDirectories ?? Array.Empty<string>();
        public IReadOnlyList<string> SourceGovernanceRoots => _sourceGovernanceRoots ?? Array.Empty<string>();
        public bool BlockBuildOnError => _blockBuildOnError;

        public void Configure(
            string referenceLocale, string[] releaseLocales, LocalizationCatalogAsset catalogAsset, LocalizationGlossaryAsset glossaryAsset,
            TableManifestBinding[] tables, string[] requiredKeys = null, string[] sourceGovernanceRoots = null, AllowlistEntryData[] allowlist = null,
            bool blockBuildOnError = false, TableDiscoveryFolder[] discoveryFolders = null, string[] auditScanSourceDirectories = null,
            string[] auditScanAssetDirectories = null, string glossaryCsvPath = null, string styleGuidePath = null, string voiceSheetPath = null)
        {
            _referenceLocale = LocaleId.Normalize(referenceLocale);
            _releaseLocales = releaseLocales ?? Array.Empty<string>();
            _catalogAsset = catalogAsset; _glossaryAsset = glossaryAsset; _glossaryCsvPath = glossaryCsvPath ?? "";
            if (styleGuidePath != null) _styleGuidePath = styleGuidePath;
            if (voiceSheetPath != null) _voiceSheetPath = voiceSheetPath;
            _tables = tables ?? Array.Empty<TableManifestBinding>();
            _discoveryFolders = discoveryFolders ?? Array.Empty<TableDiscoveryFolder>();
            _auditScanSourceDirectories = auditScanSourceDirectories ?? Array.Empty<string>();
            _auditScanAssetDirectories = auditScanAssetDirectories ?? Array.Empty<string>();
            _requiredKeys = requiredKeys ?? Array.Empty<string>();
            _sourceGovernanceRoots = sourceGovernanceRoots ?? Array.Empty<string>();
            _allowlist = allowlist ?? Array.Empty<AllowlistEntryData>();
            _blockBuildOnError = blockBuildOnError;
        }

        public Dictionary<string, string> BuildHeaderLocaleMap()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (_headerLocaleAliases != null)
                for (int i = 0; i < _headerLocaleAliases.Length; i++)
                    if (!string.IsNullOrWhiteSpace(_headerLocaleAliases[i].ColumnHeader) && !string.IsNullOrWhiteSpace(_headerLocaleAliases[i].LocaleCode))
                        map[_headerLocaleAliases[i].ColumnHeader.Trim()] = LocaleId.Normalize(_headerLocaleAliases[i].LocaleCode);
            return map;
        }

        public List<TableManifestBinding> ResolveAllTableBindings(string projectRootPath = null)
        {
            string root = ResolveProjectRoot(projectRootPath);
            var list = new List<TableManifestBinding>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (_tables != null)
                for (int i = 0; i < _tables.Length; i++)
                    if (!string.IsNullOrWhiteSpace(_tables[i].TableId) && seen.Add(_tables[i].TableId.Trim())) list.Add(_tables[i]);

            if (_discoveryFolders != null)
            {
                for (int f = 0; f < _discoveryFolders.Length; f++)
                {
                    var folder = _discoveryFolders[f];
                    string dir = ResolveFullPath(root, folder.SourceCsvDirectory);
                    if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                    string[] files = Directory.GetFiles(dir, "*.csv", folder.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    for (int c = 0; c < files.Length; c++)
                    {
                        string name = Path.GetFileName(files[c]);
                        if (MatchesExclude(name, folder.ExcludeFilePatterns)) continue;
                        string tid = Path.GetFileNameWithoutExtension(files[c]);
                        if (!seen.Add(tid)) continue;
                        LocalizationTableAsset target = string.IsNullOrWhiteSpace(folder.TargetAssetDirectory) ? null
                            : AssetDatabase.LoadAssetAtPath<LocalizationTableAsset>(CombineUnityPath(folder.TargetAssetDirectory, tid + ".asset"));
                        list.Add(new TableManifestBinding
                        {
                            TableId = tid, Role = folder.DefaultRole, SourceCsvPath = files[c], TargetAsset = target,
                            MaxUiLabelChars = folder.MaxUiLabelChars > 0 ? folder.MaxUiLabelChars : 28,
                            MaxUiExpansionRatio = folder.MaxUiExpansionRatio > 0 ? folder.MaxUiExpansionRatio : 2.2
                        });
                    }
                }
            }
            return list;
        }

        public LocalizationAuditManifest ToCoreManifest(IEnumerable<LocKey> extraRequiredKeys = null, string projectRootPath = null)
        {
            var m = new LocalizationAuditManifest { ReferenceLocale = ReferenceLocale, ReleaseLocales = new List<string>(_releaseLocales ?? Array.Empty<string>()) };
            foreach (var b in ResolveAllTableBindings(projectRootPath))
                m.Tables.Add(new LocalizationTableAuditSpec(b.TableId, b.Role, b.MaxUiLabelChars > 0 ? b.MaxUiLabelChars : 28, b.MaxUiExpansionRatio > 0 ? b.MaxUiExpansionRatio : 2.2));

            var reqSeen = new HashSet<LocKey>();
            if (_requiredKeys != null) foreach (var s in _requiredKeys) if (LocKey.TryParse(s, out var k) && reqSeen.Add(k)) m.RequiredKeys.Add(k);
            if (extraRequiredKeys != null) foreach (var k in extraRequiredKeys) if (k.IsValid && reqSeen.Add(k)) m.RequiredKeys.Add(k);
            if (_allowlist != null) foreach (var a in _allowlist) m.Allowlist.Add(new LocalizationAuditAllowlistEntry(a.GateId, a.TableId, a.KeyPattern, a.Locale, a.Reason));
            return m;
        }

        internal static string ResolveProjectRoot(string overrideRoot) =>
            !string.IsNullOrWhiteSpace(overrideRoot) ? Path.GetFullPath(overrideRoot) : Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        internal static string ResolveFullPath(string root, string path) =>
            string.IsNullOrWhiteSpace(path) ? "" : (Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(root, path)));

        internal static string CombineUnityPath(string dir, string file) => (dir ?? "").Trim().Replace('\\', '/').TrimEnd('/') + "/" + file;

        private static bool MatchesExclude(string fileName, string[] patterns)
        {
            if (patterns == null) return false;
            for (int i = 0; i < patterns.Length; i++)
            {
                string p = (patterns[i] ?? "").Trim();
                if (p.Length == 0) continue;
                bool sw = p.StartsWith("*", StringComparison.Ordinal), ew = p.EndsWith("*", StringComparison.Ordinal);
                if (sw && ew && p.Length > 2 && fileName.IndexOf(p.Substring(1, p.Length - 2), StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (sw && fileName.EndsWith(p.Substring(1), StringComparison.OrdinalIgnoreCase)) return true;
                if (ew && fileName.StartsWith(p.Substring(0, p.Length - 1), StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(fileName, p, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }
}
