using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using ZeroEngine.Localization.Editor;
using Object = UnityEngine.Object;

namespace ZeroEngine.Localization.Tests
{
    public sealed class LocalizationRuntimeAndEditorTests
    {
        private readonly List<Object> _owned = new List<Object>();
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            RuntimeLocalizationHub.ResetForTests();
            LocalizationAuditService.ClearRegistrations();
            _tempDir = Path.Combine(Path.GetTempPath(), "ze-loc-tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            RuntimeLocalizationHub.ResetForTests();
            LocalizationAuditService.ClearRegistrations();
            for (int i = _owned.Count - 1; i >= 0; i--)
            {
                if (_owned[i] != null && !EditorUtility.IsPersistent(_owned[i]))
                    Object.DestroyImmediate(_owned[i]);
            }
            _owned.Clear();
            if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        [Test]
        public void TableCompiler_AndRuntimeHub_SupportOneWayCompileAndStrictLocaleSwitching()
        {
            string csvPath = Path.Combine(_tempDir, "UI_Content.csv");
            File.WriteAllText(
                csvPath,
                "Field,Default,zh-TW,en-US,ja-JP\n" +
                "PressAnyKey,按任意键继续,按任意鍵繼續,Press any key,キーを押してください\n" +
                "Glossary,术语,術語,Glossary,用語\n",
                new UTF8Encoding(false));

            var tableAsset = Own(ScriptableObject.CreateInstance<LocalizationTableAsset>());
            var catalogAsset = Own(ScriptableObject.CreateInstance<LocalizationCatalogAsset>());
            var manifestAsset = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());

            catalogAsset.Configure("zh-CN", new[] { "zh-CN", "zh-TW", "en-US", "ja-JP" }, new[] { tableAsset });
            manifestAsset.Configure(
                "zh-CN",
                new[] { "zh-CN", "zh-TW", "en-US", "ja-JP" },
                catalogAsset,
                glossaryAsset: null,
                new[]
                {
                    new TableManifestBinding
                    {
                        TableId = "UI_Content",
                        Role = LocalizationTableRole.UiLabel,
                        SourceCsvPath = csvPath,
                        TargetAsset = tableAsset
                    }
                },
                requiredKeys: new[] { "UI_Content/PressAnyKey", "UI_Content/Glossary" });

            var compileResult = LocalizationTableCompiler.CompileAll(manifestAsset, _tempDir);
            Assert.That(compileResult.Succeeded, Is.True);
            Assert.That(compileResult.CompiledTables, Is.EqualTo(1));
            Assert.That(tableAsset.SourceHash, Is.Not.Empty);

            RuntimeLocalizationHub.Configure(catalogAsset);
            int events = 0;
            RuntimeLocalizationHub.ActiveLocaleChanged += (_, __) => events++;

            RuntimeLocalizationHub.SetLocale("zh-Hant-HK");
            Assert.That(RuntimeLocalizationHub.ActiveLocaleCode, Is.EqualTo("zh-TW"));
            Assert.That(RuntimeLocalizationHub.GetOrFallback(new LocKey("UI_Content", "Glossary")), Is.EqualTo("術語"));
            Assert.That(RuntimeLocalizationHub.GetNativeLanguageName("zh-TW"), Is.EqualTo("繁體中文"));
            Assert.That(events, Is.EqualTo(1));

            RuntimeLocalizationHub.SetLocale("ja");
            Assert.That(RuntimeLocalizationHub.ActiveLocaleCode, Is.EqualTo("ja-JP"));
            Assert.That(RuntimeLocalizationHub.GetOrFallback("UI_Content", "PressAnyKey"), Is.EqualTo("キーを押してください"));
            Assert.That(events, Is.EqualTo(2));

            // Audit passes with 0 blocking errors right after one-way compile
            var auditReport = LocalizationAuditService.RunAudit(manifestAsset, _tempDir);
            Assert.That(auditReport.HasBlockingErrors, Is.False, auditReport.ToMarkdownSummary());
        }

        [Test]
        public void AuditService_RunsGlossaryAndSourceGovernanceThroughManifest()
        {
            string csvPath = Path.Combine(_tempDir, "UI_Content.csv");
            File.WriteAllText(
                csvPath,
                "Field,Default,en-US\nDescLabel_Poise,架势,Balance\n",
                new UTF8Encoding(false));

            string scriptsDir = Path.Combine(_tempDir, "Scripts");
            Directory.CreateDirectory(scriptsDir);
            File.WriteAllText(
                Path.Combine(scriptsDir, "LegacyUi.cs"),
                "var lang = Application.systemLanguage;\n",
                new UTF8Encoding(false));

            var tableAsset = Own(ScriptableObject.CreateInstance<LocalizationTableAsset>());
            var glossaryAsset = Own(ScriptableObject.CreateInstance<LocalizationGlossaryAsset>());
            glossaryAsset.SetFromGlossary(new LocalizationGlossary(new[]
            {
                new GlossaryTermEntry(
                    "stat.Poise", "stat",
                    new Dictionary<string, string> { ["zh-CN"] = "架势", ["en-US"] = "Poise" },
                    sourceAnchor: new LocKey("UI_Content", "DescLabel_Poise"))
            }));

            var manifestAsset = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());
            manifestAsset.Configure(
                "zh-CN",
                new[] { "zh-CN", "en-US" },
                catalogAsset: null,
                glossaryAsset: glossaryAsset,
                new[]
                {
                    new TableManifestBinding
                    {
                        TableId = "UI_Content",
                        Role = LocalizationTableRole.UiLabel,
                        SourceCsvPath = csvPath,
                        TargetAsset = tableAsset
                    }
                },
                sourceGovernanceRoots: new[] { scriptsDir });

            LocalizationTableCompiler.CompileAll(manifestAsset, _tempDir);
            var report = LocalizationAuditService.RunAudit(manifestAsset, _tempDir);

            Assert.That(report.HasBlockingErrors, Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "glossary-anchor-mismatch"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "direct-system-language-check"), Is.True);
        }

        private T Own<T>(T obj) where T : Object
        {
            _owned.Add(obj);
            return obj;
        }

        [Test]
        public void CatalogProvider_HubFormatting_AndFolderAutoDiscoveryWorkTogether()
        {
            string csvDir = Path.Combine(_tempDir, "CsvTables");
            string scanDir = Path.Combine(_tempDir, "ScanRoot");
            Directory.CreateDirectory(csvDir);
            Directory.CreateDirectory(scanDir);

            File.WriteAllText(
                Path.Combine(csvDir, "HUD.csv"),
                "Field,Default,de-DE,en-US\nDmgFmt,造成 {0:0.0} 点伤害,Verursacht {0:0.0} Schaden,Deals {0:0.0} damage\nBadFmt,{0},{0,{0}\n",
                new UTF8Encoding(false));
            File.WriteAllText(
                Path.Combine(scanDir, "UntrackedTable.csv"),
                "Field,Default,en-US\nX,甲,A\n",
                new UTF8Encoding(false));

            var tableAsset = Own(ScriptableObject.CreateInstance<LocalizationTableAsset>());
            var catalogAsset = Own(ScriptableObject.CreateInstance<LocalizationCatalogAsset>());
            var manifestAsset = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());

            // Explicit binding for HUD targetAsset + DiscoveryFolder + AuditScanSourceDirectories catching UntrackedTable.csv
            manifestAsset.Configure(
                "zh-CN",
                new[] { "zh-CN", "de-DE", "en-US" },
                catalogAsset,
                glossaryAsset: null,
                tables: new[]
                {
                    new TableManifestBinding
                    {
                        TableId = "HUD",
                        Role = LocalizationTableRole.UiLabel,
                        SourceCsvPath = Path.Combine(csvDir, "HUD.csv"),
                        TargetAsset = tableAsset
                    }
                },
                discoveryFolders: new[]
                {
                    new TableDiscoveryFolder
                    {
                        SourceCsvDirectory = csvDir,
                        DefaultRole = LocalizationTableRole.General
                    }
                },
                auditScanSourceDirectories: new[] { scanDir });

            Assert.That(LocalizationTableCompiler.CompileAll(manifestAsset, _tempDir).Succeeded, Is.True);
            catalogAsset.Configure("zh-CN", new[] { "zh-CN", "de-DE", "en-US" }, new[] { tableAsset });
            RuntimeLocalizationHub.Configure(catalogAsset);

            var diags = new List<LocalizationRuntimeDiagnostic>();
            RuntimeLocalizationHub.DiagnosticRaised += d => diags.Add(d);

            RuntimeLocalizationHub.SetLocale("de-DE");
            Assert.That(RuntimeLocalizationHub.GetFormattedOrFallback("HUD", "DmgFmt", 12.5), Is.EqualTo("Verursacht 12,5 Schaden"));
            Assert.That(RuntimeLocalizationHub.GetOrFallback("HUD", "MissingKey"), Is.EqualTo("[MissingKey]"));
            Assert.That(diags.Any(d => d.Kind == LocalizationRuntimeDiagnosticKind.MissingKey), Is.True);

            // Async LocalizedTextService shares the exact same catalog via CatalogLocalizationProvider
            using (var asyncService = new LocalizedTextService(
                RuntimeLocalizationHub.CreateAsyncProvider(),
                new LocalizationServiceOptions { DefaultLocale = "en-US", RequiredTables = new[] { "HUD" } }))
            {
                Assert.That(asyncService.InitializeAsync().GetAwaiter().GetResult().Success, Is.True);
                var asyncRes = asyncService.GetStringAsync("HUD", "DmgFmt", new object[] { 3.5 }).GetAwaiter().GetResult();
                Assert.That(asyncRes.Success, Is.True);
                Assert.That(asyncRes.Value, Is.EqualTo("Deals 3.5 damage"));
            }

            var auditReport = LocalizationAuditService.RunAudit(manifestAsset, _tempDir);
            Assert.That(auditReport.Findings.Any(f => f.RuleCode == "untracked-source-table"), Is.True);
        }

        [Test]
        public void RuntimeHub_FormatsUiGrammar_WithOverlays_AndCompilerSyncsDeltaCsv()
        {
            string csvPath = Path.Combine(_tempDir, "UI.csv");
            File.WriteAllText(csvPath, "Field,Default,ko-KR,fr-FR,ja-JP\nGain,{0} 获得,{0}{ko:을/를} 획득,Effet {fr:de}{0},\n", new UTF8Encoding(false));

            var tableAsset = Own(ScriptableObject.CreateInstance<LocalizationTableAsset>());
            var catalogAsset = Own(ScriptableObject.CreateInstance<LocalizationCatalogAsset>());
            var manifestAsset = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());
            manifestAsset.Configure("zh-CN", new[] { "zh-CN", "ko-KR", "fr-FR", "ja-JP" }, catalogAsset, null, new[]
            {
                new TableManifestBinding { TableId = "UI", Role = LocalizationTableRole.General, SourceCsvPath = csvPath, TargetAsset = tableAsset }
            });

            // Export missing ja-JP delta -> merge translation back -> compile
            string delta = LocalizationTableCompiler.ExportDeltaCsvForLocale(manifestAsset, "ja-JP", projectRootPath: _tempDir);
            Assert.That(delta, Does.Contain("Gain"));
            var mergeRes = LocalizationTableCompiler.MergeDeltaCsvIntoSources(manifestAsset, "ja-JP", "TableId,Key,Reference(zh-CN),Translation(ja-JP),Notes\nUI,Gain,{0} 获得,{0}を獲得,\n", _tempDir);
            Assert.That(mergeRes.UpdatedCells, Is.EqualTo(1));
            Assert.That(LocalizationTableCompiler.CompileAll(manifestAsset, _tempDir).Succeeded, Is.True);

            catalogAsset.Configure("zh-CN", new[] { "zh-CN", "ko-KR", "fr-FR", "ja-JP" }, new[] { tableAsset });
            var dlcOverlay = new InMemoryLocalizationCatalog(new[]
            {
                new InMemoryLocalizationTable("UI", new[] { "ja-JP" }, new[]
                {
                    new LocalizationEntryRecord("DlcKey", new Dictionary<string, string> { ["ja-JP"] = "DLC専用" })
                })
            });
            RuntimeLocalizationHub.Configure(catalogAsset.WithOverlays(dlcOverlay));

            RuntimeLocalizationHub.SetLocale("ko-KR");
            Assert.That(RuntimeLocalizationHub.GetFormattedOrFallback("UI", "Gain", "출혈"), Is.EqualTo("출혈을 획득"));
            RuntimeLocalizationHub.SetLocale("fr-FR");
            Assert.That(RuntimeLocalizationHub.GetFormattedOrFallback("UI", "Gain", "Étourdissement"), Is.EqualTo("Effet d'Étourdissement"));
            RuntimeLocalizationHub.SetLocale("ja-JP");
            Assert.That(RuntimeLocalizationHub.GetFormattedOrFallback("UI", "Gain", "剣"), Is.EqualTo("剣を獲得"));
            Assert.That(RuntimeLocalizationHub.GetOrFallback("UI", "DlcKey"), Is.EqualTo("DLC専用"));
        }
    }
}
