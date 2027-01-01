using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.Localization.Tests
{
    public sealed class LocalizationCoreTests
    {
        [Test]
        public void LocaleRegistry_EnforcesStrictScriptSeparation_AndAuthoritativeNativeNames()
        {
            var reg = LocaleRegistry.Default;
            var supportedWithTw = new[] { "zh-CN", "zh-TW", "en-US", "ja-JP", "ko-KR", "fr-FR" };
            var supportedWithoutTw = new[] { "zh-CN", "en-US", "ja-JP" };

            Assert.That(reg.GetNativeName("zh-CN"), Is.EqualTo("简体中文"));
            Assert.That(reg.GetNativeName("zh-TW"), Is.EqualTo("繁體中文"));
            Assert.That(reg.GetNativeName("zh-Hant"), Is.EqualTo("繁體中文"));
            Assert.That(reg.GetNativeName("ko-KR"), Is.EqualTo("한국어"));

            Assert.That(reg.ResolveCanonical("zh-Hant-HK", supportedWithTw, "en-US"), Is.EqualTo("zh-TW"));
            Assert.That(reg.ResolveCanonical("zh-Hans-SG", supportedWithTw, "en-US"), Is.EqualTo("zh-CN"));
            Assert.That(
                reg.ResolveCanonical("zh-TW", supportedWithoutTw, "en-US", strictScriptSeparation: true),
                Is.EqualTo("en-US"),
                "zh-TW must NEVER silently degrade to zh-CN under strict script separation.");
            Assert.That(
                reg.ResolveFromSystemLanguageName("ChineseTraditional", supportedWithTw, "en-US"),
                Is.EqualTo("zh-TW"));
            Assert.That(
                reg.ResolveFromSystemLanguageName("Japanese", supportedWithTw, "en-US"),
                Is.EqualTo("ja-JP"));
            Assert.That(
                reg.ResolveFromSystemLanguageName("Korean", supportedWithTw, "en-US"),
                Is.EqualTo("ko-KR"));
        }

        [Test]
        public void CsvCodec_PreservesRealNewlines_AndDoesNotUnescapeLiteralBackslashN()
        {
            const string csv = "Field,Default,en-US,zh-TW\n" +
                               "LineA,\"第一行\n第二行\",\"Line 1\nLine 2\",\"第一行\n第二行\"\n" +
                               "BadEsc,\"含\\n字面\",\"Has\\nLiteral\",\"含\\n字面\"\n";

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Default"] = "zh-CN" };
            var table = LocalizationCsvCodec.ParseTable("UI_Content", csv, map);

            Assert.That(table.Keys.Count, Is.EqualTo(2));
            Assert.That(table.TryGetExact("LineA", "zh-CN", out string realNl), Is.True);
            Assert.That(realNl, Is.EqualTo("第一行\n第二行"));

            Assert.That(table.TryGetExact("BadEsc", "en-US", out string bad), Is.True);
            Assert.That(bad, Is.EqualTo("Has\\nLiteral"));
            Assert.That(LinguisticLinters.ContainsLiteralEscapeArtifact(bad, out string art), Is.True);
            Assert.That(art, Is.EqualTo("\\n"));

            string roundTrip = LocalizationCsvCodec.SerializeTable(table, "Field");
            var reparsed = LocalizationCsvCodec.ParseTable("UI_Content", roundTrip);
            Assert.That(reparsed.TryGetExact("LineA", "en-US", out string rtVal), Is.True);
            Assert.That(rtVal, Is.EqualTo("Line 1\nLine 2"));
        }

        [Test]
        public void KoreanGrammar_SelectsExactParticlesForBatchimRieulAndDigits()
        {
            // 출혈 (혈 ends in ㄹ batchim!) -> 을 / 이 / 은 / 과 / 로 (NOT 으로!)
            Assert.That(KoreanGrammar.SelectParticle("출혈", "을/를"), Is.EqualTo("을"));
            Assert.That(KoreanGrammar.SelectParticle("출혈", "이/가"), Is.EqualTo("이"));
            Assert.That(KoreanGrammar.SelectParticle("출혈", "으로/로"), Is.EqualTo("로"));

            // 화상 (상 ends in ㅇ non-ㄹ batchim) -> 을 / 으로
            Assert.That(KoreanGrammar.SelectParticle("화상", "을/를"), Is.EqualTo("을"));
            Assert.That(KoreanGrammar.SelectParticle("화상", "으로/로"), Is.EqualTo("으로"));

            // 연소 (소 has no batchim) -> 를 / 가 / 는 / 와 / 로
            Assert.That(KoreanGrammar.SelectParticle("연소", "을/를"), Is.EqualTo("를"));
            Assert.That(KoreanGrammar.SelectParticle("연소", "이/가"), Is.EqualTo("가"));
            Assert.That(KoreanGrammar.SelectParticle("연소", "은/는"), Is.EqualTo("는"));
            Assert.That(KoreanGrammar.SelectParticle("연소", "과/와"), Is.EqualTo("와"));
            Assert.That(KoreanGrammar.SelectParticle("연소", "으로/로"), Is.EqualTo("로"));

            // Skips brackets and TMP tags
            Assert.That(KoreanGrammar.SelectParticle("<color=#FF0000>[연소]</color>", "을/를"), Is.EqualTo("를"));

            // Digits: 3(삼 -> batchim), 2(이 -> no batchim), 1(일 -> ㄹ batchim)
            Assert.That(KoreanGrammar.SelectParticle("3", "을/를"), Is.EqualTo("을"));
            Assert.That(KoreanGrammar.SelectParticle("2", "을/를"), Is.EqualTo("를"));
            Assert.That(KoreanGrammar.SelectParticle("1", "으로/로"), Is.EqualTo("로"));
            Assert.That(KoreanGrammar.SelectParticle("3", "으로/로"), Is.EqualTo("으로"));
        }

        [Test]
        public void FrenchGrammar_HandlesVowelsAccentsMuteHAndAspiratedH()
        {
            Assert.That(FrenchGrammar.SelectElision("Étourdissement", "de"), Is.EqualTo("d'"));
            Assert.That(FrenchGrammar.SelectElision("attaque", "le"), Is.EqualTo("l'"));
            Assert.That(FrenchGrammar.SelectElision("honneur", "de"), Is.EqualTo("d'"));
            Assert.That(FrenchGrammar.SelectElision("héros", "de"), Is.EqualTo("de "));
            Assert.That(FrenchGrammar.SelectElision("hache", "la"), Is.EqualTo("la "));
            Assert.That(FrenchGrammar.SelectElision("hall", "le"), Is.EqualTo("le "));
            Assert.That(FrenchGrammar.SelectElision("HUD", "le"), Is.EqualTo("le "));
            Assert.That(FrenchGrammar.SelectElision("Yue", "de"), Is.EqualTo("de "));
            Assert.That(FrenchGrammar.SelectElision("Ying", "de"), Is.EqualTo("de "));
            Assert.That(FrenchGrammar.SelectElision("Ypres", "de"), Is.EqualTo("d'"));
            Assert.That(FrenchGrammar.SelectElision("saignement", "de"), Is.EqualTo("de "));
            Assert.That(FrenchGrammar.SelectElision("<color=#FFAA00>[Écrasement]</color>", "de"), Is.EqualTo("d'"));
        }

        [Test]
        public void CldrPluralRules_CoverEnglishFrenchRussianPolishAndCjk()
        {
            Assert.That(CldrPluralRules.GetCardinalCategory("en-US", 0), Is.EqualTo(LocalePluralCategory.Other));
            Assert.That(CldrPluralRules.GetCardinalCategory("en-US", 1), Is.EqualTo(LocalePluralCategory.One));
            Assert.That(CldrPluralRules.GetCardinalCategory("en-US", 2), Is.EqualTo(LocalePluralCategory.Other));

            Assert.That(CldrPluralRules.GetCardinalCategory("fr-FR", 0), Is.EqualTo(LocalePluralCategory.One));
            Assert.That(CldrPluralRules.GetCardinalCategory("fr-FR", 1), Is.EqualTo(LocalePluralCategory.One));
            Assert.That(CldrPluralRules.GetCardinalCategory("fr-FR", 2), Is.EqualTo(LocalePluralCategory.Other));

            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 1), Is.EqualTo(LocalePluralCategory.One));
            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 21), Is.EqualTo(LocalePluralCategory.One));
            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 2), Is.EqualTo(LocalePluralCategory.Few));
            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 24), Is.EqualTo(LocalePluralCategory.Few));
            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 5), Is.EqualTo(LocalePluralCategory.Many));
            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 11), Is.EqualTo(LocalePluralCategory.Many));
            Assert.That(CldrPluralRules.GetCardinalCategory("ru-RU", 14), Is.EqualTo(LocalePluralCategory.Many));

            Assert.That(CldrPluralRules.GetCardinalCategory("pl-PL", 1), Is.EqualTo(LocalePluralCategory.One));
            Assert.That(CldrPluralRules.GetCardinalCategory("pl-PL", 21), Is.EqualTo(LocalePluralCategory.Many));
            Assert.That(CldrPluralRules.GetCardinalCategory("pl-PL", 22), Is.EqualTo(LocalePluralCategory.Few));

            Assert.That(CldrPluralRules.GetCardinalCategory("zh-CN", 1), Is.EqualTo(LocalePluralCategory.Other));
            Assert.That(CldrPluralRules.GetCardinalCategory("ja-JP", 1), Is.EqualTo(LocalePluralCategory.Other));
        }

        [Test]
        public void Glossary_JsonRoundTrip_AndCatalogValidationCatchAnchorDriftAndForbiddenTerms()
        {
            var term = new GlossaryTermEntry(
                conceptId: "stat.Poise",
                domain: "stat",
                canonicalByLocale: new Dictionary<string, string>
                {
                    ["zh-CN"] = "架势",
                    ["en-US"] = "Poise",
                    ["es-ES"] = "Acumulación"
                },
                sourceAnchor: new LocKey("UI_Content", "DescLabel_Poise"),
                forbiddenTermsByLocale: new Dictionary<string, IReadOnlyList<string>>
                {
                    ["en-US"] = new[] { "Stagger Resistance" },
                    ["es-ES"] = new[] { "carga" }
                },
                maxUiLength: 16,
                notes: "Core combat poise term");

            var glossary = new LocalizationGlossary(new[] { term });
            string json = LocalizationGlossaryCodec.ToJson(glossary);
            var reparsed = LocalizationGlossaryCodec.FromJson(json);

            Assert.That(reparsed.Count, Is.EqualTo(1));
            Assert.That(reparsed.TryGet("stat.Poise", out var loaded), Is.True);
            Assert.That(loaded.SourceAnchor, Is.EqualTo(new LocKey("UI_Content", "DescLabel_Poise")));
            Assert.That(loaded.GetForbiddenTerms("es-ES"), Contains.Item("carga"));

            var table = new InMemoryLocalizationTable(
                "UI_Content",
                new[] { "zh-CN", "en-US", "es-ES" },
                new[]
                {
                    new LocalizationEntryRecord("DescLabel_Poise", new Dictionary<string, string>
                    {
                        ["zh-CN"] = "架势",
                        ["en-US"] = "Balance", // Anchor mismatch!
                        ["es-ES"] = "Acumulación"
                    }),
                    new LocalizationEntryRecord("Buff_Tip", new Dictionary<string, string>
                    {
                        ["zh-CN"] = "每层生效",
                        ["en-US"] = "Grants Stagger Resistance", // Forbidden!
                        ["es-ES"] = "Cada carga activa efecto" // Forbidden!
                    })
                });
            var catalog = new InMemoryLocalizationCatalog(new[] { table });

            var findings = reparsed.ValidateCatalog(catalog, new[] { "zh-CN", "en-US", "es-ES" });
            Assert.That(findings.Any(f => f.RuleCode == "glossary-anchor-mismatch" && f.Locale == "en-US"), Is.True);
            Assert.That(findings.Any(f => f.RuleCode == "glossary-forbidden-term" && f.Locale == "en-US"), Is.True);
            Assert.That(findings.Any(f => f.RuleCode == "glossary-forbidden-term" && f.Locale == "es-ES"), Is.True);
        }

        [Test]
        public void AuditRunner_DetectsAllCoreGates_AndHonorsExplicitAllowlist()
        {
            var locales = new[] { "zh-CN", "zh-TW", "en-US", "ko-KR", "fr-FR", "ru-RU" };

            var sourceTable = new InMemoryLocalizationTable("UI_Content", locales, new[]
            {
                new LocalizationEntryRecord("ShortBtn", new Dictionary<string, string>
                {
                    ["zh-CN"] = "保存",
                    ["zh-TW"] = "保存",
                    ["en-US"] = "Save",
                    ["ko-KR"] = "저장",
                    ["fr-FR"] = "Sauvegarder la partie immédiatement", // UI length overflow
                    ["ru-RU"] = "Сохранить"
                })
            });

            var runtimeTable = new InMemoryLocalizationTable("UI_Content", locales, new[]
            {
                new LocalizationEntryRecord("ShortBtn", new Dictionary<string, string>
                {
                    ["zh-CN"] = "保存",
                    ["zh-TW"] = "设置", // Simplified-only token in zh-TW + drift!
                    ["en-US"] = "Save\\nNow", // Literal \n + drift!
                    ["ko-KR"] = "[연소]을 적용", // Korean batchim mismatch!
                    ["fr-FR"] = "Effet de attaque【1】", // French elision clash + CJK punctuation!
                    ["ru-RU"] = "Урон от {buff:Bleed}" // Oblique case risk (warning)
                }),
                new LocalizationEntryRecord("RuntimeOnlyKey", new Dictionary<string, string>
                {
                    ["zh-CN"] = "漏同步",
                    ["zh-TW"] = "", // Empty translation!
                    ["en-US"] = "Unsynced",
                    ["ko-KR"] = "누락",
                    ["fr-FR"] = "Non synchronisé",
                    ["ru-RU"] = "Не синхронизировано"
                })
            });

            var manifest = new LocalizationAuditManifest
            {
                ReferenceLocale = "zh-CN",
                ReleaseLocales = new List<string>(locales),
                Tables = new List<LocalizationTableAuditSpec>
                {
                    new LocalizationTableAuditSpec("UI_Content", LocalizationTableRole.UiLabel, maxUiLabelChars: 24, maxUiExpansionRatio: 2.0)
                },
                RequiredKeys = new List<LocKey>
                {
                    new LocKey("UI_Content", "DescSection_glossary")
                }
            };

            var dialogueSource = new FakeDialogueSource(new[]
            {
                new DialogueAuditNode(
                    "Conv1", "42", true,
                    defaultMenuText: "好的",
                    defaultDialogueText: "好的，我去看看。",
                    localizedMenuText: new Dictionary<string, string>(), // Missing localized MenuText!
                    localizedDialogueText: new Dictionary<string, string> { ["en-US"] = "Sure, I'll check." })
            });

            var sourceFiles = new[]
            {
                new SourceGovernanceFile("Assets/Scripts/BadUi.cs",
                    "var isZh = Application.systemLanguage == SystemLanguage.Chinese;\n" +
                    "if (code.StartsWith(\"zh\")) return \"繁体中文\";\n" +
                    "var ok = Application.systemLanguage; // loc-audit-ignore\n")
            };

            var report = LocalizationAuditRunner.Run(manifest, new LocalizationAuditInput
            {
                SourceCatalog = new InMemoryLocalizationCatalog(new[] { sourceTable }, locales, "zh-CN"),
                RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { runtimeTable }, locales, "zh-CN"),
                DialogueSources = new IDialogueAuditSource[] { dialogueSource },
                SourceFiles = sourceFiles
            });

            Assert.That(report.HasBlockingErrors, Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "runtime-only-key"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "source-runtime-value-drift"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "literal-escape-artifact"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "empty-translation"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "required-key-missing" && f.EntryKey == "DescSection_glossary"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "simplified-in-traditional-chinese"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "korean-batchim-mismatch"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "french-elision-clash"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "cjk-punctuation-in-non-cjk"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "oblique-case-inflection-risk" && f.Severity == LocalizationAuditSeverity.Warning), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "dialogue-menu-fallback-to-default"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "direct-system-language-check" && f.EntryKey == "L1"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "ambiguous-zh-prefix-check" && f.EntryKey == "L2"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "simplified-traditional-chinese-endonym" && f.EntryKey == "L2"), Is.True);
            Assert.That(report.Findings.Any(f => f.EntryKey == "L3"), Is.False, "Line with // loc-audit-ignore must be skipped.");

            string json = report.ToJson();
            Assert.That(json, Does.Contain("runtime-only-key"));
            Assert.That(report.ToMarkdownSummary(), Does.Contain("# Localization Audit Report"));

            // Verify manifest JSON round-trip and allowlist filtering
            manifest.Allowlist.Add(new LocalizationAuditAllowlistEntry(
                LocalizationAuditGateId.RequiredKeyContract, "UI_Content", "DescSection_glossary", "*", "Planned"));
            var roundTripped = LocalizationAuditManifestCodec.FromJson(LocalizationAuditManifestCodec.ToJson(manifest));
            var filteredReport = LocalizationAuditRunner.Run(roundTripped, new LocalizationAuditInput
            {
                RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { runtimeTable }, locales, "zh-CN")
            });
            Assert.That(filteredReport.Findings.Any(f => f.RuleCode == "required-key-missing"), Is.False);
        }

        private sealed class FakeDialogueSource : IDialogueAuditSource
        {
            private readonly DialogueAuditNode[] _nodes;
            public FakeDialogueSource(DialogueAuditNode[] nodes) { _nodes = nodes; }
            public string SourceName => "TestDialogueDb";
            public IEnumerable<DialogueAuditNode> EnumerateNodes() => _nodes;
        }

        [Test]
        public void ProductionAuditChecks_CatchDuplicateCsvKeys_RichTextImbalance_UnfinishedTokens_AndSingleCharScInZhTw()
        {
            const string csvWithDupe = "Field,Default,zh-TW,en-US\n" +
                                       "KeyA,按住查看详情,按住查看详細,Hold for details\n" +
                                       "KeyB,正常繁体,臺灣發動恢復後方準確裡面系統,Normal\n" +
                                       "KeyC,<color=#FFF>加粗</color>,<color=#FFF><b>漏闭合</color>,<color=#FFF>TODO finish</color>\n" +
                                       "KeyD,???,???,???\n" +
                                       "KeyA,重复行,重複行,Duplicate row\n";

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Default"] = "zh-CN" };
            var srcTable = LocalizationCsvCodec.ParseTable("UI_Test", csvWithDupe, map);
            Assert.That(srcTable.DuplicateKeys.Count, Is.EqualTo(1));
            Assert.That(srcTable.DuplicateKeys[0].Key, Is.EqualTo("KeyA"));

            var manifest = new LocalizationAuditManifest
            {
                ReferenceLocale = "zh-CN",
                ReleaseLocales = new List<string> { "zh-CN", "zh-TW", "en-US" }
            };
            var report = LocalizationAuditRunner.Run(manifest, new LocalizationAuditInput
            {
                SourceCatalog = new InMemoryLocalizationCatalog(new[] { srcTable }, manifest.ReleaseLocales, "zh-CN"),
                RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { srcTable }, manifest.ReleaseLocales, "zh-CN"),
                UntrackedSourceTables = new[] { "Assets/Orphan.csv" },
                UntrackedRuntimeTables = new[] { "Assets/Outside/RogueTable.asset" }
            });

            Assert.That(report.Findings.Any(f => f.RuleCode == "duplicate-key" && f.EntryKey == "KeyA"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "untracked-source-table"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "untracked-runtime-table"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "unbalanced-richtext-tag" && f.EntryKey == "KeyC" && f.Locale == "zh-TW"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "unfinished-placeholder-token" && f.EntryKey == "KeyC" && f.Locale == "en-US"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "unfinished-placeholder-token" && f.EntryKey == "KeyD"), Is.False,
                "Intentional ??? present in reference text must not trigger false positive.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "simplified-in-traditional-chinese" && f.EntryKey == "KeyB"), Is.False,
                "Authentic zh-TW dual-use chars (臺灣發動恢復後方準確裡面系統) must have 0 false positives.");
            Assert.That(LinguisticLinters.FindSimplifiedTokensInTraditionalChinese("按住查看详細"), Contains.Item("详"));
            Assert.That(LinguisticLinters.FindSimplifiedTokensInTraditionalChinese("精準蓄力射出 2 把<飞刃>"), Is.Empty,
                "Legacy XML tag identifiers like <飞刃> must not trigger zh-TW simplified prose false positives.");
            Assert.That(LinguisticLinters.ContainsUntranslatedCjkInNonCjk(
                "Gain 1 <buff=蓄力箭> every 14 seconds.", LocaleRegistry.Default.GetProfileOrDefault("en-US")), Is.False,
                "Legacy runtime tag IDs like <buff=蓄力箭> must not trigger untranslated CJK prose false positives.");
            Assert.That(LinguisticLinters.FindKoreanHardcodedParticlesAfterTags("{buff:Bleed}을 부여"), Is.Not.Empty);
            Assert.That(LinguisticLinters.FindKoreanHardcodedParticlesAfterTags("{buff:Bleed}{ko:을/를} 부여"), Is.Empty);
            Assert.That(LinguisticLinters.FindUnbalancedRichTextTags("<BLEED> <noparse><b>raw</noparse>"), Is.Empty);
            Assert.That(LocaleRegistry.Default.GetNativeName("nl-NL"), Is.EqualTo("Nederlands"));
        }

        [Test]
        public void Glossary_CsvRoundTrip_MultiAnchor_AndOptInBodyTermDriftWorkEndToEnd()
        {
            var term = new GlossaryTermEntry(
                conceptId: "stat.Poise",
                domain: "stat",
                canonicalByLocale: new Dictionary<string, string> { ["zh-CN"] = "架势", ["en-US"] = "Poise" },
                sourceAnchor: new LocKey("UI_Content", "DescLabel_Poise"),
                allowedVariantsByLocale: new Dictionary<string, IReadOnlyList<string>> { ["en-US"] = new[] { "Poise Damage" } },
                forbiddenTermsByLocale: new Dictionary<string, IReadOnlyList<string>> { ["en-US"] = new[] { "Posture" } },
                maxUiLength: 16,
                notes: "Core combat stat",
                extraAnchors: new[] { new LocKey("Stat_Name", "Poise") },
                enforceInBodyText: true);

            var glossary = new LocalizationGlossary(new[] { term });
            string csv = LocalizationGlossaryCodec.ToCsv(glossary, new[] { "zh-CN", "en-US" });
            var reparsed = LocalizationGlossaryCodec.FromCsv(csv);

            Assert.That(reparsed.TryGet("stat.Poise", out var loaded), Is.True);
            Assert.That(loaded.SourceAnchors.Count, Is.EqualTo(2));
            Assert.That(loaded.EnforceInBodyText, Is.True);
            Assert.That(loaded.GetAllowedVariants("en-US"), Contains.Item("Poise Damage"));
            Assert.That(loaded.GetForbiddenTerms("en-US"), Contains.Item("Posture"));

            var uiTable = new InMemoryLocalizationTable("UI_Content", new[] { "zh-CN", "en-US" }, new[]
            {
                new LocalizationEntryRecord("DescLabel_Poise", new Dictionary<string, string> { ["zh-CN"] = "架势", ["en-US"] = "Poise" }),
                new LocalizationEntryRecord("Skill_Break", new Dictionary<string, string> { ["zh-CN"] = "削减目标架势", ["en-US"] = "Reduces target balance" })
            });
            var statTable = new InMemoryLocalizationTable("Stat_Name", new[] { "zh-CN", "en-US" }, new[]
            {
                new LocalizationEntryRecord("Poise", new Dictionary<string, string> { ["zh-CN"] = "架势", ["en-US"] = "Balance" })
            });

            var findings = reparsed.ValidateCatalog(
                new InMemoryLocalizationCatalog(new ILocalizationTableSnapshot[] { uiTable, statTable }),
                new[] { "zh-CN", "en-US" },
                referenceLocale: "zh-CN");

            Assert.That(findings.Any(f => f.RuleCode == "glossary-anchor-mismatch" && f.TableId == "Stat_Name"), Is.True);
            Assert.That(findings.Any(f => f.RuleCode == "glossary-body-term-drift" && f.EntryKey == "Skill_Break"), Is.True);
        }

        [Test]
        public void MessageFormatter_HandlesUiGrammarPlurals_AndGate6ChecksPlaceholderParity()
        {
            Assert.That(LocalizationMessageFormatter.Format("{0}{ko:을/를} {1}개 획득했습니다.", "ko-KR", "화상", 3), Is.EqualTo("화상을 3개 획득했습니다."));
            Assert.That(LocalizationMessageFormatter.Format("{0}{ko:으로/로} 전환합니다.", "ko-KR", "출혈"), Is.EqualTo("출혈로 전환합니다."));
            Assert.That(LocalizationMessageFormatter.Format("Effet {fr:de}{0} / {fr:de}{1}", "fr-FR", "Étourdissement", "Hache"), Is.EqualTo("Effet d'Étourdissement / de Hache"));
            Assert.That(LocalizationMessageFormatter.Format("{plural:0|one=# удар|few=# удара|many=# ударов|other=# ударов}", "ru-RU", 3), Is.EqualTo("3 удара"));
            Assert.That(LocalizationMessageFormatter.Format("{plural:0|one=# hit|other=# hits} ({1:0.0})", "de-DE", 1, 2.5), Is.EqualTo("1 hit (2,5)"));

            var table = new InMemoryLocalizationTable("UI", new[] { "zh-CN", "en-US", "fr-FR" }, new[]
            {
                new LocalizationEntryRecord("Reward", new Dictionary<string, string>
                {
                    ["zh-CN"] = "获得 {0} 金币（{1}）",
                    ["en-US"] = "Gained {0} gold", // Missing {1}!
                    ["fr-FR"] = "{plural:0|one=# pièce} ({1})" // Missing other branch!
                })
            });
            var report = LocalizationAuditRunner.Run(
                new LocalizationAuditManifest { ReferenceLocale = "zh-CN", ReleaseLocales = new List<string> { "zh-CN", "en-US", "fr-FR" } },
                new LocalizationAuditInput { RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { table }), ExtraRules = new ILocalizationAuditRule[] { new FakeCustomRule() } });

            Assert.That(report.Findings.Any(f => f.RuleCode == "placeholder-index-mismatch" && f.Locale == "en-US"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "format-syntax-error" && f.Locale == "fr-FR"), Is.True);
            Assert.That(report.Findings.Any(f => f.RuleCode == "custom-rule-fired"), Is.True);
        }

        [Test]
        public void CompositeCatalog_AndSyncCodec_SupportLayeredOverlaysAndSafeDeltaRoundTrip()
        {
            var baseTbl = new InMemoryLocalizationTable("UI", new[] { "zh-CN", "en-US", "ja-JP" }, new[]
            {
                new LocalizationEntryRecord("Play", new Dictionary<string, string> { ["zh-CN"] = "开始", ["en-US"] = "Play", ["ja-JP"] = "" }),
                new LocalizationEntryRecord("Quit", new Dictionary<string, string> { ["zh-CN"] = "退出", ["en-US"] = "Quit", ["ja-JP"] = "終了" })
            });
            var hotfixTbl = new InMemoryLocalizationTable("UI", new[] { "en-US" }, new[]
            {
                new LocalizationEntryRecord("Play", new Dictionary<string, string> { ["en-US"] = "Start Game" })
            });
            var composite = new CompositeLocalizationCatalog(new ILocalizationCatalog[]
            {
                new InMemoryLocalizationCatalog(new[] { hotfixTbl }),
                new InMemoryLocalizationCatalog(new[] { baseTbl })
            });

            Assert.That(composite.TryGet("UI", "Play", "en-US", out string patched), Is.True);
            Assert.That(patched, Is.EqualTo("Start Game"));
            Assert.That(composite.TryGet("UI", "Quit", "ja-JP", out string fellThrough), Is.True);
            Assert.That(fellThrough, Is.EqualTo("終了"));

            // Delta export emits ONLY missing ja-JP entry (Play), NOT already-translated Quit
            string delta = LocalizationSyncCodec.ExportDeltaCsv(new InMemoryLocalizationCatalog(new[] { baseTbl }), "ja-JP", "zh-CN");
            Assert.That(delta, Does.Contain("Play"));
            Assert.That(delta, Does.Not.Contain("Quit"));

            string returned = "TableId,Key,Reference(zh-CN),Translation(ja-JP),Notes\nUI,Play,开始,プレイ,\nUI,Quit,退出,壊れ\\n文字,\n";
            var merged = LocalizationSyncCodec.MergeDeltaCsv(baseTbl, returned, "ja-JP", out var res);
            Assert.That(res.UpdatedCells, Is.EqualTo(1));
            Assert.That(res.Warnings.Count, Is.EqualTo(1), "Literal \\n in translator delivery must be rejected.");
            Assert.That(merged.TryGetExact("Play", "ja-JP", out string mergedPlay) && mergedPlay == "プレイ", Is.True);
            Assert.That(merged.TryGetExact("Quit", "ja-JP", out string keptQuit) && keptQuit == "終了", Is.True);
            Assert.That(merged.TryGetExact("Play", "en-US", out string keptEn) && keptEn == "Play", Is.True);
        }

        [Test]
        public void SyncCodec_240_EnforcesTargetLocaleHeader_SourceHashConcurrency_AndDuplicateKeyRejection()
        {
            var baseTbl = new InMemoryLocalizationTable("UI", new[] { "zh-CN", "en-US", "fr-FR" }, new[]
            {
                new LocalizationEntryRecord("Play", new Dictionary<string, string> { ["zh-CN"] = "开始游戏", ["en-US"] = "Play", ["fr-FR"] = "" }),
                new LocalizationEntryRecord("Quit", new Dictionary<string, string> { ["zh-CN"] = "退出", ["en-US"] = "Quit", ["fr-FR"] = "" })
            });

            string exported = LocalizationSyncCodec.ExportDeltaCsv(new InMemoryLocalizationCatalog(new[] { baseTbl }), "fr-FR", "zh-CN");
            Assert.That(exported, Does.Contain("SourceHash"));
            Assert.That(exported, Does.Contain(LocalizationSyncCodec.ComputeSourceHash("开始游戏")));

            // Wrong targetLocale vs header Translation(fr-FR) -> fail closed with 0 writes
            var wrongLoc = LocalizationSyncCodec.MergeDeltaCsv(baseTbl, exported.Replace("开始游戏,,", "开始游戏,Jouer,"), "de-DE", out var wrongRes);
            Assert.That(wrongRes.UpdatedCells, Is.EqualTo(0));
            Assert.That(wrongRes.Warnings.Any(w => w.Contains("Translation(fr-FR)")), Is.True);

            // Stale SourceHash after source edit + duplicate key in delta
            string playHash = LocalizationSyncCodec.ComputeSourceHash("旧源文");
            string quitHash = LocalizationSyncCodec.ComputeSourceHash("退出");
            string staleAndDupe =
                "TableId,Key,Reference(zh-CN),Translation(fr-FR),SourceHash,Notes\n" +
                $"UI,Play,旧源文,Jouer,{playHash},\n" +
                $"UI,Quit,退出,Quitter,{quitHash},\n" +
                $"UI,Quit,退出,Sortir,{quitHash},\n";
            var merged = LocalizationSyncCodec.MergeDeltaCsv(baseTbl, staleAndDupe, "fr-FR", out var res, referenceLocale: "zh-CN", requireExplicitTableId: true);
            Assert.That(res.UpdatedCells, Is.EqualTo(1));
            Assert.That(merged.TryGetExact("Play", "fr-FR", out string pVal) && pVal == "", Is.True, "Stale SourceHash row must be rejected.");
            Assert.That(merged.TryGetExact("Quit", "fr-FR", out string qVal) && qVal == "Quitter", Is.True, "First valid row must apply while duplicate is rejected.");
            Assert.That(res.Warnings.Any(w => w.Contains("stale")), Is.True);
            Assert.That(res.Warnings.Any(w => w.Contains("duplicate")), Is.True);
        }

        [Test]
        public void Glossary_240_SeparatesAnchorAllowedFromBodyAllowed_FlagsDeadAnchors_AndScopesDialoguesByDomain()
        {
            var statTerm = new GlossaryTermEntry(
                conceptId: "stat.armor",
                domain: "inrun.stat",
                canonicalByLocale: new Dictionary<string, string> { ["zh-CN"] = "护甲", ["de-DE"] = "Rüstung" },
                sourceAnchor: new LocKey("UI_Stats", "Armor"),
                allowedVariantsByLocale: new Dictionary<string, IReadOnlyList<string>>(),
                forbiddenTermsByLocale: null,
                enforceInBodyText: true,
                bodyAllowedVariantsByLocale: new Dictionary<string, IReadOnlyList<string>> { ["de-DE"] = new[] { "Rüstungsboost" } });
            var deadAnchorTerm = new GlossaryTermEntry(
                conceptId: "stat.ghost",
                domain: "inrun.stat",
                canonicalByLocale: new Dictionary<string, string> { ["zh-CN"] = "幽灵", ["de-DE"] = "Geist" },
                sourceAnchor: new LocKey("UI_Stats", "MissingKey"));
            var dlgTerm = new GlossaryTermEntry(
                conceptId: "dialogue.garrison",
                domain: "dialogue.worldview",
                canonicalByLocale: new Dictionary<string, string> { ["zh-CN"] = "驻军", ["de-DE"] = "Garnison" },
                forbiddenTermsByLocale: new Dictionary<string, IReadOnlyList<string>> { ["de-DE"] = new[] { "Wehrmacht" } });

            var glossary = new LocalizationGlossary(new[] { statTerm, deadAnchorTerm, dlgTerm });
            // Verify CSV & JSON roundtrip preserves BodyAllowed
            var rtCsv = LocalizationGlossaryCodec.FromCsv(LocalizationGlossaryCodec.ToCsv(glossary, new[] { "zh-CN", "de-DE" }));
            var rtJson = LocalizationGlossaryCodec.FromJson(LocalizationGlossaryCodec.ToJson(glossary));
            Assert.That(rtCsv.TryGet("stat.armor", out var cTerm) && cTerm.GetBodyAllowedVariants("de-DE").Contains("Rüstungsboost"), Is.True);
            Assert.That(rtJson.TryGet("stat.armor", out var jTerm) && jTerm.GetBodyAllowedVariants("de-DE").Contains("Rüstungsboost"), Is.True);

            var statsTable = new InMemoryLocalizationTable("UI_Stats", new[] { "zh-CN", "de-DE" }, new[]
            {
                // Using BodyAllowed ("Rüstungsboost") at an Anchor MUST FAIL!
                new LocalizationEntryRecord("Armor", new Dictionary<string, string> { ["zh-CN"] = "护甲", ["de-DE"] = "Rüstungsboost" }),
                // Using BodyAllowed in body text MUST PASS without body-term-drift!
                new LocalizationEntryRecord("ArmorTip", new Dictionary<string, string> { ["zh-CN"] = "提升护甲", ["de-DE"] = "Gewährt Rüstungsboost" }),
                // Dialogue-only forbidden word inside a TextTable must NOT false-hit TextTables!
                new LocalizationEntryRecord("HistoryNote", new Dictionary<string, string> { ["zh-CN"] = "历史", ["de-DE"] = "Wehrmacht" })
            });
            var dlgSource = new FakeDialogueSource(new[]
            {
                new DialogueAuditNode("Sifu_Base", "51", false, "选项", "驻军来了",
                    new Dictionary<string, string>(),
                    new Dictionary<string, string> { ["de-DE"] = "Die Wehrmacht kommt." })
            });

            var report = LocalizationAuditRunner.Run(
                new LocalizationAuditManifest { ReferenceLocale = "zh-CN", ReleaseLocales = new List<string> { "zh-CN", "de-DE" } },
                new LocalizationAuditInput
                {
                    RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { statsTable }, new[] { "zh-CN", "de-DE" }, "zh-CN"),
                    Glossary = rtCsv,
                    DialogueSources = new IDialogueAuditSource[] { dlgSource }
                });

            Assert.That(report.Coverage.TablesAudited, Is.EqualTo(1));
            Assert.That(report.Coverage.KeysAudited, Is.EqualTo(3));
            Assert.That(report.Coverage.DialogueNodesAudited, Is.EqualTo(1));
            Assert.That(report.Coverage.GlossaryTermsLoaded, Is.EqualTo(3));
            Assert.That(report.Coverage.GlossaryAnchorsChecked, Is.EqualTo(2));

            Assert.That(report.Findings.Any(f => f.RuleCode == "glossary-anchor-mismatch" && f.EntryKey == "Armor"), Is.True, "BodyAllowed must not satisfy SourceAnchor.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "glossary-body-term-drift" && f.EntryKey == "ArmorTip"), Is.False, "BodyAllowed must satisfy body check.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "glossary-anchor-missing" && f.EntryKey == "MissingKey"), Is.True, "Missing anchor key must emit Error.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "glossary-forbidden-term" && f.EntryKey == "HistoryNote"), Is.False, "Dialogue-only domain must not scan TextTables.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "glossary-dialogue-forbidden-term" && f.EntryKey == "Sifu_Base:51"), Is.True, "Dialogue-only forbidden must catch dialogue node.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "dialogue-nonplayer-menu-empty" && f.Severity == LocalizationAuditSeverity.Warning), Is.True, "Non-player empty MenuText must emit Warning, not Error.");
            Assert.That(report.Findings.Any(f => f.RuleCode == "dialogue-menu-fallback-to-default" && f.EntryKey == "Sifu_Base:51"), Is.False);
        }

        [Test]
        public void StyleGuideAndVoiceSheet_RoundtripLosslessly_AndGate12FlagsDeAiAndRegionalCalques()
        {
            var guide = new LocalizationStyleGuide(
                projectName: "POB",
                projectTone: "Gritty dark cyberpunk roguelite with sharp character banter.",
                includeDefaultDeAiRules: true,
                categoryRules: new[]
                {
                    new LocalizationCategoryStyleRule(LocalizationTableRole.UiLabel, "Ultra-concise action verb", new[] { "No trailing period" }, new[] { "Full sentences" }, maxCharsHint: 18),
                    new LocalizationCategoryStyleRule(LocalizationTableRole.Dialogue, "Natural spoken subtext", new[] { "Match VoiceSheet register" })
                },
                localeRules: new[]
                {
                    new LocalizationLocaleStyleRule(
                        "ja-JP",
                        register: "Per-character spoken register",
                        guidelines: new[] { "Avoid textbook あなた" },
                        preferredReplacements: new Dictionary<string, string> { ["飲料"] = "ドリンク" },
                        antiPatternExamples: new[] { new LocalizationAntiPatternExample("それはあなたのものです", "ほら、お前にやるよ", "Natural spoken tone") })
                },
                customRules: new[]
                {
                    new LocalizationStyleRule("custom-corp-slang", "en-US", @"\bsynergy-driven\b", LocalizationAuditSeverity.Error, "de-ai", "Use plain combat English.")
                },
                disabledDefaultRuleIds: new[] { "deai-excessive-emdash" });

            var rtGuide = LocalizationStyleGuideCodec.FromJson(LocalizationStyleGuideCodec.ToJson(guide));
            Assert.That(rtGuide.ProjectName, Is.EqualTo("POB"));
            Assert.That(rtGuide.TryGetCategoryRule(LocalizationTableRole.UiLabel, out var catRule) && catRule.MaxCharsHint == 18, Is.True);
            Assert.That(rtGuide.TryGetLocaleRule("ja-JP", out var locRule) && locRule.AntiPatternExamples.Count == 1, Is.True);
            Assert.That(rtGuide.DisabledDefaultRuleIds.Contains("deai-excessive-emdash"), Is.True);

            var voices = new LocalizationVoiceSheet(new[]
            {
                new LocalizationCharacterVoice("1", "Yue", "Dry deadpan protagonist", "Terse, grounded", "タメ口", "私", "あんた/名前", "반말", "", "Drops honorifics with Robo", new[] { "あなた", "Hehe" }, new[] { "别废话了->Cut the chatter." }),
                new LocalizationCharacterVoice("10", "Robo", "Cheery AI drone", "Snappy, upbeat", "軽い丁寧語", "ボク", "キミ", "해요체", "", "Calls Yue by name")
            });
            var rtVoices = LocalizationVoiceSheetCodec.FromCsv(LocalizationVoiceSheetCodec.ToCsv(voices));
            Assert.That(rtVoices.Count, Is.EqualTo(2));
            Assert.That(rtVoices.TryGetByIdOrName("1", null, out var yue) && yue.RegisterJa == "タメ口" && yue.ForbiddenWords.Contains("あなた"), Is.True);

            var tbl = new InMemoryLocalizationTable("UI_Content", new[] { "zh-CN", "zh-TW", "en-US", "ja-JP" }, new[]
            {
                new LocalizationEntryRecord("Pause", new Dictionary<string, string> { ["zh-CN"] = "菜单", ["zh-TW"] = "菜單", ["en-US"] = "Utilize menu", ["ja-JP"] = "アイドルモード" }),
                new LocalizationEntryRecord("Clean", new Dictionary<string, string> { ["zh-CN"] = "确认", ["zh-TW"] = "確認", ["en-US"] = "Confirm", ["ja-JP"] = "確認" })
            });
            var dlg = new FakeDialogueSource(new[]
            {
                new DialogueAuditNode("W/W_Home", "41", false, "", "嘿嘿，感觉也不错",
                    new Dictionary<string, string>(),
                    new Dictionary<string, string>
                    {
                        ["en-US"] = "Hehe, it seems that you like it.",
                        ["ja-JP"] = "あなたは大丈夫ですか。この飲料をどうぞ。",
                        ["zh-TW"] = "嘿嘿，感覺也不錯",
                        ["ko-KR"] = "당신은 괜찮아요?"
                    })
            });

            // Default StyleGuide must keep all Gate 12 findings non-blocking (Warning only, 0 Errors)!
            var defaultReport = LocalizationAuditRunner.Run(
                new LocalizationAuditManifest { ReferenceLocale = "zh-CN", ReleaseLocales = new List<string> { "zh-CN", "zh-TW", "en-US", "ja-JP", "ko-KR" } },
                new LocalizationAuditInput
                {
                    RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { tbl }, new[] { "zh-CN", "zh-TW", "en-US", "ja-JP" }, "zh-CN"),
                    DialogueSources = new IDialogueAuditSource[] { dlg },
                    StyleGuide = LocalizationStyleGuide.Default
                });

            var gate12 = defaultReport.Findings.Where(f => f.GateId == LocalizationAuditGateId.StyleAndDeAi).ToList();
            Assert.That(gate12.All(f => f.Severity == LocalizationAuditSeverity.Warning), Is.True, "Built-in Gate 12 rules must default to Warning.");
            Assert.That(gate12.Any(f => f.RuleCode == "deai-tw-mainland-terms" && f.EntryKey == "Pause"), Is.True);
            Assert.That(gate12.Any(f => f.RuleCode == "deai-en-buzzwords" && f.EntryKey == "Pause"), Is.True);
            Assert.That(gate12.Any(f => f.RuleCode == "deai-ja-cn-calque" && f.EntryKey == "Pause"), Is.True);
            Assert.That(gate12.Any(f => f.RuleCode == "deai-en-cn-interjection" && f.EntryKey == "W/W_Home:41"), Is.True);
            Assert.That(gate12.Any(f => f.RuleCode == "deai-ja-anata-overuse" && f.EntryKey == "W/W_Home:41"), Is.True);
            Assert.That(gate12.Any(f => f.RuleCode == "deai-ko-mt-pronoun" && f.EntryKey == "W/W_Home:41"), Is.True);

            var density = LocalizationStyleDensityReport.Build(defaultReport);
            Assert.That(density.TotalFindings, Is.EqualTo(gate12.Count));
            Assert.That(density.TopHotspots.Count, Is.GreaterThanOrEqualTo(2));
            Assert.That(density.ToMarkdown(), Does.Contain("Style & De-AI Density Report"));
        }

        [Test]
        public void PromptPackAndReviewDiff_PreserveContextGlossaryTokens_AndRejectStaleOrBrokenEdits()
        {
            var glossary = new LocalizationGlossary(new[]
            {
                new GlossaryTermEntry("stat.haste", "inrun.stat", new Dictionary<string, string> { ["zh-CN"] = "急速", ["en-US"] = "Haste" }),
                new GlossaryTermEntry("dialogue.network", "dialogue.worldview", new Dictionary<string, string> { ["zh-CN"] = "网络", ["ko-KR"] = "네트워크" }, forbiddenTermsByLocale: new Dictionary<string, IReadOnlyList<string>> { ["ko-KR"] = new[] { "인터넷" } })
            });
            var voices = new LocalizationVoiceSheet(new[]
            {
                new LocalizationCharacterVoice("1", "Yue", "Deadpan lead", "Sharp, brief", "タメ口", "私", "あんた", "반말")
            });

            var dlgNodes = new[]
            {
                new DialoguePromptNode("Robo/Robo_Home", "1", "DialogueText", "10", "Robo", false, "欢迎回来！", "Welcome back!"),
                new DialoguePromptNode("Robo/Robo_Home", "2", "DialogueText", "1", "Yue", true, "网络又断了？", "Is the internet down again?", "10", "Robo"),
                new DialoguePromptNode("Robo/Robo_Home", "3", "DialogueText", "10", "Robo", false, "正在重连中...", "Reconnecting...")
            };
            var pack = LocalizationPromptPackCodec.BuildDialoguePromptPack(dlgNodes, "ko-KR", LocalizationStyleGuide.Default, voices, glossary, contextWindow: 1);
            Assert.That(pack.Count, Is.EqualTo(3));
            Assert.That(pack[1].ContextBefore.Count, Is.EqualTo(1));
            Assert.That(pack[1].ContextAfter.Count, Is.EqualTo(1));
            Assert.That(pack[1].SpeakerSummary, Does.Contain("반말"));
            Assert.That(pack[1].MatchedGlossary.Count, Is.EqualTo(1));
            Assert.That(pack[1].MatchedGlossary[0].ConceptId, Is.EqualTo("dialogue.network"));

            var rtPack = LocalizationPromptPackCodec.FromJsonLines(LocalizationPromptPackCodec.ToJsonLines(pack));
            Assert.That(rtPack.Count, Is.EqualTo(3));
            Assert.That(rtPack[1].SourceHash, Is.EqualTo(pack[1].SourceHash));
            Assert.That(rtPack[1].MatchedGlossary[0].Forbidden, Contains.Item("인터넷"));

            // Table review diff guards: approved passes, unapproved skipped, stale SourceHash rejected, broken placeholder rejected
            var baseTbl = new InMemoryLocalizationTable("Buff_Des", new[] { "zh-CN", "en-US" }, new[]
            {
                new LocalizationEntryRecord("B1", new Dictionary<string, string> { ["zh-CN"] = "急速提高{0}%", ["en-US"] = "Utilize +{0}% Haste" }),
                new LocalizationEntryRecord("B2", new Dictionary<string, string> { ["zh-CN"] = "造成{0}伤害", ["en-US"] = "Deal {0} dmg" }),
                new LocalizationEntryRecord("B3", new Dictionary<string, string> { ["zh-CN"] = "护盾+{0}", ["en-US"] = "Shield +{0}" }),
                new LocalizationEntryRecord("B4", new Dictionary<string, string> { ["zh-CN"] = "生命+{0}", ["en-US"] = "HP +{0}" })
            });

            var diffs = new List<LocalizationReviewDiffEntry>
            {
                new LocalizationReviewDiffEntry { ItemId = "Buff_Des/B1", TableOrConversation = "Buff_Des", EntryKey = "B1", Locale = "en-US", ReferenceText = "急速提高{0}%", SourceHash = LocalizationSyncCodec.ComputeSourceHash("急速提高{0}%"), OldText = "Utilize +{0}% Haste", NewText = "Grants +{0}% Haste", ChangeTag = "de-ai", Rationale = "Drop AI verb utilize", Approved = true },
                new LocalizationReviewDiffEntry { ItemId = "Buff_Des/B2", TableOrConversation = "Buff_Des", EntryKey = "B2", Locale = "en-US", ReferenceText = "造成{0}伤害", SourceHash = LocalizationSyncCodec.ComputeSourceHash("造成{0}伤害"), OldText = "Deal {0} dmg", NewText = "Deals {0} damage", ChangeTag = "idiom", Rationale = "Pending review", Approved = false },
                new LocalizationReviewDiffEntry { ItemId = "Buff_Des/B3", TableOrConversation = "Buff_Des", EntryKey = "B3", Locale = "en-US", ReferenceText = "旧源文", SourceHash = LocalizationSyncCodec.ComputeSourceHash("旧源文"), OldText = "Shield +{0}", NewText = "+{0} Shield", ChangeTag = "concise", Rationale = "Stale hash", Approved = true },
                new LocalizationReviewDiffEntry { ItemId = "Buff_Des/B4", TableOrConversation = "Buff_Des", EntryKey = "B4", Locale = "en-US", ReferenceText = "生命+{0}", SourceHash = LocalizationSyncCodec.ComputeSourceHash("生命+{0}"), OldText = "HP +{0}", NewText = "HP boost (dropped placeholder!)", ChangeTag = "de-ai", Rationale = "Broken token", Approved = true }
            };

            var rtDiffs = LocalizationReviewDiffCodec.FromCsv(LocalizationReviewDiffCodec.ToCsv(diffs));
            Assert.That(rtDiffs.Count, Is.EqualTo(4));
            Assert.That(LocalizationReviewDiffCodec.ToMarkdownReviewTable(rtDiffs), Does.Contain("Grants +{0}% Haste"));

            var updated = LocalizationReviewDiffCodec.ApplyApprovedDiffToTable(baseTbl, rtDiffs, "en-US", out var applyRes);
            Assert.That(applyRes.AppliedCount, Is.EqualTo(1));
            Assert.That(applyRes.SkippedUnapproved, Is.EqualTo(1));
            Assert.That(applyRes.RejectedStaleHash, Is.EqualTo(1));
            Assert.That(applyRes.RejectedBrokenTokens, Is.EqualTo(1));
            Assert.That(updated.TryGetExact("B1", "en-US", out string b1) && b1 == "Grants +{0}% Haste", Is.True);
            Assert.That(updated.TryGetExact("B2", "en-US", out string b2) && b2 == "Deal {0} dmg", Is.True);
            Assert.That(updated.TryGetExact("B4", "en-US", out string b4) && b4 == "HP +{0}", Is.True);
        }

        [Test]
        public void LocaleIdCacheAndTableFastPaths_PreserveExactSemanticsAcrossCanonicalAndAliasInputs()
        {
            Assert.That(LocaleId.Normalize(null), Is.EqualTo(""));
            Assert.That(LocaleId.Normalize(""), Is.EqualTo(""));
            Assert.That(LocaleId.Normalize("   "), Is.EqualTo(""));
            Assert.That(LocaleId.Normalize("zh_Hant_HK"), Is.EqualTo("zh-HK"));
            Assert.That(LocaleId.Normalize("zh_Hant_HK"), Is.EqualTo("zh-HK"));
            Assert.That(LocaleId.Normalize("  zh-hans-cn "), Is.EqualTo("zh-CN"));
            Assert.That(new LocaleId("zh_CN").Script, Is.EqualTo(LocaleScript.Hans));
            Assert.That(new LocaleId("zh_TW").Script, Is.EqualTo(LocaleScript.Hant));

            var reg = LocaleRegistry.Default;
            Assert.That(reg.TryGetProfile("zh-CN", out var zhCn) && zhCn.CanonicalCode == "zh-CN", Is.True);
            Assert.That(reg.TryGetProfile("  zh-CN  ", out var zhCnTrim) && ReferenceEquals(zhCnTrim, zhCn), Is.True);
            Assert.That(reg.TryGetProfile("zh_Hans_CN", out var zhHans) && ReferenceEquals(zhHans, zhCn), Is.True);
            Assert.That(reg.TryGetProfile("zh-Hant", out var zhTw) && zhTw.CanonicalCode == "zh-TW", Is.True);

            var pairs = new[]
            {
                new KeyValuePair<string, string>("zh_Hans_CN", "你好"),
                new KeyValuePair<string, string>("en-US", "Hello")
            };
            var rec = LocalizationEntryRecord.Create("Greeting", pairs.Length, pairs, (arr, idx) => arr[idx], "note");
            var tbl = new InMemoryLocalizationTable("UI", new[] { "zh-CN", "en-US" }, new[] { rec });
            Assert.That(tbl.TryGetExact("Greeting", "zh-CN", out string cn) && cn == "你好", Is.True);
            Assert.That(tbl.TryGetExact("Greeting", "zh-cn", out string cnLower) && cnLower == "你好", Is.True);
            Assert.That(tbl.TryGetExact("Greeting", "zh_Hans_CN", out string cnAlias) && cnAlias == "你好", Is.True);
            Assert.That(tbl.TryGetExact("Greeting", "en_us", out string en) && en == "Hello", Is.True);
            Assert.That(tbl.TryGetExact("Greeting", "", out _), Is.False);
        }

        private sealed class FakeCustomRule : ILocalizationAuditRule
        {
            public string GateId => "gate.custom-test";
            public void Evaluate(LocalizationAuditContext ctx) =>
                ctx.Emit(LocalizationAuditSeverity.Info, GateId, "custom-rule-fired", "*", "*", "*", "ok");
        }
    }
}
