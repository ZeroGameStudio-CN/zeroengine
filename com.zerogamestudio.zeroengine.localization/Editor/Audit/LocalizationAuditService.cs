using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ZeroEngine.Localization.Editor
{
    /// <summary>Payload passed to zero-glue <c>[InitializeOnLoad]</c> package contributors (e.g. TMP Gate 10, Description Gate 4 &amp; 6).</summary>
    public sealed class LocalizationAuditAutoContribution
    {
        public LocalizationAuditAutoContribution(LocalizationProjectManifestAsset manifest, ILocalizationCatalog runtimeCatalog, string projectRootPath = null)
        { Manifest = manifest; RuntimeCatalog = runtimeCatalog; ProjectRootPath = projectRootPath; }

        public LocalizationProjectManifestAsset Manifest { get; }
        public ILocalizationCatalog RuntimeCatalog { get; }
        public string ProjectRootPath { get; }
        public List<LocKey> RequiredKeys { get; } = new List<LocKey>();
        public List<ILocalizationEntryValidator> EntryValidators { get; } = new List<ILocalizationEntryValidator>();
        public List<ILocalizationAuditRule> ExtraRules { get; } = new List<ILocalizationAuditRule>();
        public IFontCoverageAuditSource DefaultFontCoverageSource { get; set; }
    }

    /// <summary>
    /// Editor orchestration service wiring manifests, compilers, auto-registered optional ZeroEngine modules,
    /// composable rules, and optional release build gating into <see cref="LocalizationAuditRunner"/>.
    /// </summary>
    public static class LocalizationAuditService
    {
        private static readonly List<Action<LocalizationAuditAutoContribution>> AutoContributors = new List<Action<LocalizationAuditAutoContribution>>();
        private static readonly List<ILocalizationAuditRule> Rules = new List<ILocalizationAuditRule>();
        private static readonly List<ILocalizationEntryValidator> EntryValidators = new List<ILocalizationEntryValidator>();
        private static readonly List<ILocalizationTableAdapter> TableAdapters = new List<ILocalizationTableAdapter>();
        private static readonly List<IDialogueAuditSource> DialogueSources = new List<IDialogueAuditSource>();
        private static readonly List<ILocalizationRequiredKeysProvider> RequiredKeyProviders = new List<ILocalizationRequiredKeysProvider>();
        private static IFontCoverageAuditSource _fontCoverageSource;

        /// <summary>Registers a zero-glue optional package contributor invoked automatically on every audit run.</summary>
        public static void RegisterAutoContributor(Action<LocalizationAuditAutoContribution> contributor)
        { if (contributor != null && !AutoContributors.Contains(contributor)) AutoContributors.Add(contributor); }

        public static void RegisterRule(ILocalizationAuditRule rule) { if (rule != null && !Rules.Contains(rule)) Rules.Add(rule); }
        public static void RegisterEntryValidator(ILocalizationEntryValidator v) { if (v != null && !EntryValidators.Contains(v)) EntryValidators.Add(v); }
        public static void RegisterTableAdapter(ILocalizationTableAdapter a) { if (a != null && !TableAdapters.Contains(a)) TableAdapters.Add(a); }
        public static void RegisterDialogueSource(IDialogueAuditSource s) { if (s != null && !DialogueSources.Contains(s)) DialogueSources.Add(s); }
        public static void RegisterRequiredKeysProvider(ILocalizationRequiredKeysProvider p) { if (p != null && !RequiredKeyProviders.Contains(p)) RequiredKeyProviders.Add(p); }
        public static void SetFontCoverageSource(IFontCoverageAuditSource s) => _fontCoverageSource = s;

        public static void ClearRegistrations()
        { Rules.Clear(); EntryValidators.Clear(); TableAdapters.Clear(); DialogueSources.Clear(); RequiredKeyProviders.Clear(); _fontCoverageSource = null; }

        public static LocalizationAuditReport RunAudit(
            LocalizationProjectManifestAsset manifestAsset,
            string projectRootPath = null,
            IReadOnlyList<ILocalizationEntryValidator> extraValidators = null,
            IReadOnlyList<IDialogueAuditSource> extraDialogueSources = null,
            IFontCoverageAuditSource overrideFontCoverageSource = null,
            bool includeAutoContributors = true)
        {
            if (manifestAsset == null) throw new ArgumentNullException(nameof(manifestAsset));

            var sourceCatalog = LocalizationTableCompiler.BuildSourceCatalog(manifestAsset, projectRootPath);
            var runtimeCatalog = LocalizationTableCompiler.BuildRuntimeCatalog(manifestAsset, TableAdapters, projectRootPath);
            LocalizationTableCompiler.FindUntrackedTables(manifestAsset, projectRootPath, out var untrackedSrc, out var untrackedAssets);

            var reqKeys = new List<LocKey>();
            foreach (var p in RequiredKeyProviders) if (p?.GetRequiredKeys() != null) reqKeys.AddRange(p.GetRequiredKeys());
            var validators = new List<ILocalizationEntryValidator>(EntryValidators);
            if (extraValidators != null) validators.AddRange(extraValidators);
            var extraRules = new List<ILocalizationAuditRule>(Rules);
            IFontCoverageAuditSource autoFont = null;

            if (includeAutoContributors && AutoContributors.Count > 0)
            {
                var contrib = new LocalizationAuditAutoContribution(manifestAsset, runtimeCatalog ?? sourceCatalog, projectRootPath);
                foreach (var c in AutoContributors)
                    try { c(contrib); } catch (Exception ex) { Debug.LogWarning($"[ZeroEngine.Localization] Auto-contributor failed: {ex.Message}"); }
                reqKeys.AddRange(contrib.RequiredKeys);
                validators.AddRange(contrib.EntryValidators);
                extraRules.AddRange(contrib.ExtraRules);
                autoFont = contrib.DefaultFontCoverageSource;
            }

            var dialogues = new List<IDialogueAuditSource>(DialogueSources);
            if (extraDialogueSources != null) dialogues.AddRange(extraDialogueSources);

            var glossary = manifestAsset.GlossaryAsset != null
                ? manifestAsset.GlossaryAsset.ToGlossary()
                : LoadGlossaryCsvFallback(manifestAsset, projectRootPath);

            return LocalizationAuditRunner.Run(manifestAsset.ToCoreManifest(reqKeys, projectRootPath), new LocalizationAuditInput
            {
                SourceCatalog = sourceCatalog,
                RuntimeCatalog = runtimeCatalog,
                Glossary = glossary,
                Registry = LocaleRegistry.Default,
                EntryValidators = validators,
                DialogueSources = dialogues,
                FontCoverageSource = overrideFontCoverageSource ?? _fontCoverageSource ?? autoFont,
                SourceFiles = CollectSourceFiles(manifestAsset, projectRootPath),
                UntrackedSourceTables = untrackedSrc,
                UntrackedRuntimeTables = untrackedAssets,
                ExtraRules = extraRules
            });
        }

        public static void WriteReports(LocalizationAuditReport report, string jsonOutputPath, string markdownOutputPath = null)
        {
            if (report == null) throw new ArgumentNullException(nameof(report));
            WriteIfSet(jsonOutputPath, report.ToJson(true));
            WriteIfSet(markdownOutputPath, report.ToMarkdownSummary());
        }

        private static void WriteIfSet(string path, string content)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, content, new UTF8Encoding(false));
        }

        private static LocalizationGlossary LoadGlossaryCsvFallback(LocalizationProjectManifestAsset m, string rootOverride)
        {
            if (m == null || string.IsNullOrWhiteSpace(m.GlossaryCsvPath)) return LocalizationGlossary.Empty;
            string full = LocalizationProjectManifestAsset.ResolveFullPath(LocalizationProjectManifestAsset.ResolveProjectRoot(rootOverride), m.GlossaryCsvPath);
            return !string.IsNullOrEmpty(full) && File.Exists(full) ? LocalizationGlossaryCodec.FromCsv(File.ReadAllText(full, Encoding.UTF8), m.BuildHeaderLocaleMap()) : LocalizationGlossary.Empty;
        }

        private static List<SourceGovernanceFile> CollectSourceFiles(LocalizationProjectManifestAsset m, string rootOverride)
        {
            var files = new List<SourceGovernanceFile>();
            if (m.SourceGovernanceRoots == null || m.SourceGovernanceRoots.Count == 0) return files;
            string root = LocalizationProjectManifestAsset.ResolveProjectRoot(rootOverride);
            foreach (var rel in m.SourceGovernanceRoots)
            {
                string dir = LocalizationProjectManifestAsset.ResolveFullPath(root, rel);
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                foreach (var fp in Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
                {
                    string display = fp.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? fp.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/') : fp.Replace('\\', '/');
                    files.Add(new SourceGovernanceFile(display, File.ReadAllText(fp, Encoding.UTF8)));
                }
            }
            return files;
        }
    }

    /// <summary>Opt-in release build gate blocking player builds when manifests with <c>BlockBuildOnError=true</c> report errors.</summary>
    public sealed class LocalizationBuildGate : IPreprocessBuildWithReport
    {
        public int callbackOrder => 10;
        public void OnPreprocessBuild(BuildReport report)
        {
            foreach (var m in LocalizationEditorMenus.FindAllManifests())
            {
                if (!m.BlockBuildOnError) continue;
                var audit = LocalizationAuditService.RunAudit(m);
                if (audit.HasBlockingErrors)
                    throw new BuildFailedException($"[ZeroEngine.Localization] Build blocked by '{m.name}': {audit.ErrorCount} error(s).\n{audit.ToMarkdownSummary(20)}");
            }
        }
    }
}
