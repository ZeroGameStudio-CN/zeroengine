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

        [Test]
        public void TableCompiler_240_PreservesDefaultHeaderAndBom_AndSyncsCatalogAsset()
        {
            string csvPath = Path.Combine(_tempDir, "UI_Default.csv");
            File.WriteAllText(csvPath, "Field,Default,ja-JP\nHello,你好,\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            var tableAsset = Own(ScriptableObject.CreateInstance<LocalizationTableAsset>());
            var catalogAsset = Own(ScriptableObject.CreateInstance<LocalizationCatalogAsset>());
            var manifestAsset = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());
            manifestAsset.Configure("zh-CN", new[] { "zh-CN", "ja-JP" }, catalogAsset, null, new[]
            {
                new TableManifestBinding { TableId = "UI_Default", Role = LocalizationTableRole.UiLabel, SourceCsvPath = csvPath, TargetAsset = tableAsset }
            });

            string delta = LocalizationTableCompiler.ExportDeltaCsvForLocale(manifestAsset, "ja-JP", projectRootPath: _tempDir);
            string translated = delta.Replace(",你好,,", ",你好,こんにちは,");
            var merge = LocalizationTableCompiler.MergeDeltaCsvIntoSources(manifestAsset, "ja-JP", translated, _tempDir);
            Assert.That(merge.UpdatedCells, Is.EqualTo(1));

            byte[] savedBytes = File.ReadAllBytes(csvPath);
            Assert.That(savedBytes.Length >= 3 && savedBytes[0] == 0xEF && savedBytes[1] == 0xBB && savedBytes[2] == 0xBF, Is.False, "Must preserve no-BOM encoding.");
            string savedText = Encoding.UTF8.GetString(savedBytes);
            Assert.That(savedText, Does.StartWith("Field,Default,ja-JP\n"), "Must preserve Default column alias rather than rewriting to zh-CN.");

            var compile = LocalizationTableCompiler.CompileAll(manifestAsset, _tempDir, createMissingAssets: false, syncCatalogAsset: true);
            Assert.That(compile.Succeeded, Is.True);
            Assert.That(catalogAsset.TableIds, Contains.Item("UI_Default"));
            Assert.That(catalogAsset.TryGetExact("UI_Default", "Hello", "ja-JP", out string ja) && ja == "こんにちは", Is.True);

            // Fail-closed foreign asset guard: an existing non-LocalizationTableAsset file at Assets/.../UI_Default.asset must be refused.
            string fakeAssetsDir = Path.Combine(_tempDir, "Assets", "FakeDialogueTables");
            Directory.CreateDirectory(fakeAssetsDir);
            string foreignFile = Path.Combine(fakeAssetsDir, "UI_Default.asset");
            File.WriteAllText(foreignFile, "%YAML 1.1\n# Pixel Crushers TextTable sentinel\n", new UTF8Encoding(false));
            Assert.That(LocalizationTableCompiler.IsForeignAssetAtPath("Assets/FakeDialogueTables/UI_Default.asset", _tempDir), Is.True);

            var guardManifest = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());
            guardManifest.Configure(
                "zh-CN",
                new[] { "zh-CN", "ja-JP" },
                catalogAsset: null,
                glossaryAsset: null,
                tables: Array.Empty<TableManifestBinding>(),
                discoveryFolders: new[]
                {
                    new TableDiscoveryFolder { SourceCsvDirectory = _tempDir, TargetAssetDirectory = "Assets/FakeDialogueTables" }
                });
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("Refusing to overwrite existing foreign asset"));
            var blocked = LocalizationTableCompiler.CompileAll(guardManifest, _tempDir, createMissingAssets: true);
            Assert.That(blocked.CreatedAssets, Is.EqualTo(0));
            Assert.That(blocked.MissingTargets, Is.GreaterThanOrEqualTo(1));
            Assert.That(File.ReadAllText(foreignFile), Does.Contain("Pixel Crushers TextTable sentinel"));
        }

        [Test]
        public void StyleGuidePromptPackAndReviewDiff_250_EndToEndInEditorService()
        {
            string csvPath = Path.Combine(_tempDir, "UI_Style.csv");
            string stylePath = Path.Combine(_tempDir, "style-guide.json");
            string voicePath = Path.Combine(_tempDir, "voice-sheet.csv");
            string packPath = Path.Combine(_tempDir, "prompt_en.jsonl");

            File.WriteAllText(csvPath, "Field,Default,en-US,zh-TW\nSkill1,发动冲刺,Utilize dash,菜單\n", new UTF8Encoding(false));
            File.WriteAllText(stylePath, LocalizationStyleGuideCodec.ToJson(new LocalizationStyleGuide("TestGame", "Crisp action RPG", includeDefaultDeAiRules: true)), new UTF8Encoding(false));
            File.WriteAllText(voicePath, LocalizationVoiceSheetCodec.ToCsv(new LocalizationVoiceSheet(new[] { new LocalizationCharacterVoice("1", "Hero", "Lead", "Crisp") })), new UTF8Encoding(false));

            var tableAsset = Own(ScriptableObject.CreateInstance<LocalizationTableAsset>());
            var manifest = Own(ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>());
            manifest.Configure(
                "zh-CN", new[] { "zh-CN", "en-US", "zh-TW" }, catalogAsset: null, glossaryAsset: null,
                tables: new[] { new TableManifestBinding { TableId = "UI_Style", Role = LocalizationTableRole.UiLabel, SourceCsvPath = csvPath, TargetAsset = tableAsset } },
                styleGuidePath: stylePath, voiceSheetPath: voicePath);
            Assert.That(LocalizationTableCompiler.CompileAll(manifest, _tempDir).Succeeded, Is.True);

            var loadedGuide = LocalizationAuditService.LoadStyleGuide(manifest, _tempDir);
            var loadedVoice = LocalizationAuditService.LoadVoiceSheet(manifest, _tempDir);
            Assert.That(loadedGuide.ProjectName, Is.EqualTo("TestGame"));
            Assert.That(loadedVoice.Count, Is.EqualTo(1));

            var before = LocalizationAuditService.RunAudit(manifest, _tempDir);
            Assert.That(before.ErrorCount, Is.EqualTo(0), "Gate 12 default rules must stay non-blocking Warnings.");
            Assert.That(before.Findings.Any(f => f.GateId == LocalizationAuditGateId.StyleAndDeAi && f.RuleCode == "deai-en-buzzwords"), Is.True);
            Assert.That(before.Findings.Any(f => f.GateId == LocalizationAuditGateId.StyleAndDeAi && f.RuleCode == "deai-tw-mainland-terms"), Is.True);

            string jsonl = LocalizationAuditService.ExportTablePromptPackForLocale(manifest, "en-US", packPath, onlyFlaggedOrEmpty: true, projectRootPath: _tempDir);
            var items = LocalizationPromptPackCodec.FromJsonLines(jsonl);
            Assert.That(items.Count, Is.EqualTo(1));
            Assert.That(items[0].StyleFlags.Any(f => f.Contains("deai-en-buzzwords")), Is.True);

            string diffCsv = LocalizationReviewDiffCodec.ToCsv(new[]
            {
                new LocalizationReviewDiffEntry
                {
                    ItemId = "UI_Style/Skill1", TableOrConversation = "UI_Style", EntryKey = "Skill1", Locale = "en-US",
                    ReferenceText = "发动冲刺", SourceHash = items[0].SourceHash,
                    OldText = "Utilize dash", NewText = "Dash", ChangeTag = "de-ai", Rationale = "Concise UI verb", Approved = true
                }
            });
            var apply = LocalizationAuditService.ApplyReviewedDiffToSources(manifest, "en-US", diffCsv, requireApproved: true, projectRootPath: _tempDir);
            Assert.That(apply.AppliedCount, Is.EqualTo(1));
            Assert.That(File.ReadAllText(csvPath, Encoding.UTF8), Does.StartWith("Field,Default,en-US,zh-TW\n"));
            Assert.That(LocalizationTableCompiler.CompileAll(manifest, _tempDir).Succeeded, Is.True);

            var after = LocalizationAuditService.RunAudit(manifest, _tempDir);
            Assert.That(after.Findings.Any(f => f.GateId == LocalizationAuditGateId.StyleAndDeAi && f.Locale == "en-US"), Is.False);
        }
    }
}
