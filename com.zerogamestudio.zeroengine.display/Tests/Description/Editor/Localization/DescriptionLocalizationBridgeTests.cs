using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Localization;
using ZeroEngine.Localization.Editor;
using Object = UnityEngine.Object;

namespace ZeroEngine.Description.Localization.Tests
{
    public sealed class DescriptionLocalizationBridgeTests
    {
        private sealed class SimpleHandler : ISemanticNamespaceHandler
        {
            public string Namespace => "buff";
            public bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution)
            {
                if (string.Equals(reference.Id, "Bleed", StringComparison.OrdinalIgnoreCase))
                {
                    string name = string.Equals(context?.LocaleCode, "ko-KR", StringComparison.OrdinalIgnoreCase) ? "출혈" : "Bleed";
                    resolution = new SemanticReferenceResolution(reference, name, "semantic.debuff");
                    return true;
                }
                resolution = null;
                return false;
            }
        }

        [Test]
        public void ContextFactory_AutoPopulatesLocaleAndCulture_AndTemplateSourceAdaptsCatalog()
        {
            var table = new InMemoryLocalizationTable(
                "UI_Content",
                new[] { "zh-CN", "zh-TW", "de-DE", "en-US" },
                new[]
                {
                    new LocalizationEntryRecord(DescriptionLabelKeys.SectionGlossary, new Dictionary<string, string>
                    {
                        ["zh-CN"] = "术语",
                        ["zh-TW"] = "術語集",
                        ["de-DE"] = "Glossar",
                        ["en-US"] = "Glossary"
                    })
                });
            var catalog = new InMemoryLocalizationCatalog(new[] { table });
            var templateSource = new LocalizationCatalogTemplateSource(catalog);

            var deCtx = DescriptionLocalizationContextFactory.Create("de-DE");
            Assert.That(deCtx.LocaleCode, Is.EqualTo("de-DE"));
            Assert.That(deCtx.Culture.Name, Is.EqualTo("de-DE"));
            Assert.That(ResolvedValue.KnownNumber(1.5).FormatDisplay("0.0", deCtx.Culture), Is.EqualTo("1,5"));

            var twCtx = DescriptionLocalizationContextFactory.Create("zh-Hant-HK");
            Assert.That(twCtx.LocaleCode, Is.EqualTo("zh-TW"));
            Assert.That(
                DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.SectionGlossary, twCtx.LocaleCode, templateSource),
                Is.EqualTo("術語集"));
        }

        [Test]
        public void EntryValidatorAndRequiredKeysContract_PlugDirectlyIntoLocalizationAuditRunner()
        {
            var registry = new DescriptionRegistry();
            registry.RegisterNamespace(new SimpleHandler());

            var descTable = new InMemoryLocalizationTable(
                "Skill_Desc",
                new[] { "zh-CN", "en-US", "ko-KR" },
                new[]
                {
                    new LocalizationEntryRecord("Slash", new Dictionary<string, string>
                    {
                        ["zh-CN"] = "造成 {0} 点伤害并施加 {buff:Bleed}。",
                        ["en-US"] = "Deals {0} damage and applies {buff:Bleed}.",
                        ["ko-KR"] = "{buff:Bleed}{ko:을/를} 부여합니다." // Missing {0}!
                    })
                });

            var manifest = new LocalizationAuditManifest
            {
                ReferenceLocale = "zh-CN",
                ReleaseLocales = new List<string> { "zh-CN", "en-US", "ko-KR" },
                Tables = new List<LocalizationTableAuditSpec>
                {
                    new LocalizationTableAuditSpec("Skill_Desc", LocalizationTableRole.GameplayDescription)
                },
                RequiredKeys = new List<LocKey>(DescriptionRequiredKeysContract.GetRequiredKeys("UI_Content"))
            };

            var report = LocalizationAuditRunner.Run(manifest, new LocalizationAuditInput
            {
                RuntimeCatalog = new InMemoryLocalizationCatalog(new[] { descTable }, new[] { "zh-CN", "en-US", "ko-KR" }, "zh-CN"),
                EntryValidators = new ILocalizationEntryValidator[]
                {
                    new DescriptionLocalizationEntryValidator(
                        registry,
                        tableFilter: (_, role) => role == LocalizationTableRole.GameplayDescription)
                }
            });

            Assert.That(report.HasBlockingErrors, Is.True);
            Assert.That(report.Findings.Any(f =>
                f.GateId == LocalizationAuditGateId.PlaceholderAndSemantic &&
                f.RuleCode == "missing-value-slot" &&
                f.EntryKey == "Slash" &&
                f.Locale == "ko-KR"), Is.True);
            Assert.That(report.Findings.Any(f =>
                f.GateId == LocalizationAuditGateId.RequiredKeyContract &&
                f.EntryKey == DescriptionLabelKeys.SectionGlossary), Is.True);
        }

        [Test]
        public void GlossarySemanticNamespaceHandler_ResolvesCanonicalLocalizedTermsInDescriptionEngine()
        {
            var glossary = new LocalizationGlossary(new[]
            {
                new GlossaryTermEntry(
                    "stat.Poise", "stat",
                    new Dictionary<string, string> { ["zh-CN"] = "架势", ["zh-TW"] = "架勢", ["en-US"] = "Poise", ["ko-KR"] = "자세" })
            });

            var reg = new DescriptionRegistry();
            reg.RegisterNamespace(new GlossarySemanticNamespaceHandler(glossary));
            var engine = new DescriptionEngine(reg);

            var koPlan = engine.Compile("{term:stat.Poise}{ko:을/를} 회복합니다.");
            var koCtx = DescriptionLocalizationContextFactory.Create("ko-KR");
            string koRendered = DescriptionEngine.FlattenSpans(engine.Resolve(koPlan, koCtx).Spans);
            Assert.That(koRendered, Is.EqualTo("[자세]를 회복합니다."));

            var twPlan = engine.Compile("恢復 {term:stat.Poise}");
            var twCtx = DescriptionLocalizationContextFactory.Create("zh-TW");
            Assert.That(DescriptionEngine.FlattenSpans(engine.Resolve(twPlan, twCtx).Spans), Is.EqualTo("恢復 [架勢]"));
        }

        [Test]
        public void GrammarParityContract_LocalizationCoreAndDescriptionEvaluatorsStayBitForBitIdentical()
        {
            // 1. Korean: ALL 28 Hangul Jongseong indices (0..27) + digits 0..9 + Latin letters × all 8 particle specs
            string[] koSpecs = { "을/를", "이/가", "은/는", "과/와", "으로/로", "아/야", "이나/나", "이랑/랑" };
            var koSamples = new List<string>();
            for (int jong = 0; jong < 28; jong++)
                koSamples.Add(((char)(0xAC00 + jong)).ToString());
            for (char d = '0'; d <= '9'; d++)
                koSamples.Add(d.ToString());
            koSamples.AddRange(new[] { "L", "M", "N", "A", "K", "<color=#FFF>[출혈]</color>", "[연소]" });

            foreach (string sample in koSamples)
            {
                foreach (string spec in koSpecs)
                {
                    Assert.That(
                        DescriptionGrammarEvaluator.EvaluateKoreanParticle(sample, spec),
                        Is.EqualTo(KoreanGrammar.SelectParticle(sample, spec)),
                        $"Korean grammar drift detected for sample='{sample}', spec='{spec}'.");
                }
            }

            // 2. French: vowels, accents, mute-h, aspirated-h, acronyms, y+vowel/consonant × all 6 forms
            string[] frSpecs = { "de", "le", "la", "que", "du", "au" };
            string[] frSamples = { "attaque", "Étourdissement", "honneur", "héros", "hache", "hall", "HUD", "Yue", "Ying", "Ypres", "saignement", "œil", "âme", "<color=#F00>[Embrasement]</color>" };
            foreach (string sample in frSamples)
            {
                foreach (string spec in frSpecs)
                {
                    Assert.That(
                        DescriptionGrammarEvaluator.EvaluateFrenchElision(sample, spec),
                        Is.EqualTo(FrenchGrammar.SelectElision(sample, spec)),
                        $"French elision drift detected for sample='{sample}', spec='{spec}'.");
                }
            }

            // 3. CLDR plurals: all 14 built-in locales × critical numeric values
            double[] values = { 0, 0.5, 1, 1.5, 2, 3, 4, 5, 10, 11, 12, 14, 21, 22, 25, 100, 101, 102, 111, 112 };
            foreach (string locale in DescriptionLabelCatalog.SupportedBuiltInLocales)
            {
                foreach (double v in values)
                {
                    string locCoreName = CldrPluralRules.GetCardinalCategory(locale, v).ToString().ToLowerInvariant();
                    string descName = DescriptionGrammarEvaluator.GetCldrPluralCategoryName(locale, v);
                    Assert.That(descName, Is.EqualTo(locCoreName),
                        $"CLDR plural drift detected for locale='{locale}', value={v}.");
                }
            }

            // Also verify standalone fallback (ExternalProvider == null) stays bit-for-bit identical to Localization.Core
            var saved = DescriptionGrammarEvaluator.ExternalProvider;
            try
            {
                DescriptionGrammarEvaluator.ExternalProvider = null;
                foreach (string sample in koSamples)
                    foreach (string spec in koSpecs)
                        Assert.That(DescriptionGrammarEvaluator.EvaluateKoreanParticle(sample, spec), Is.EqualTo(KoreanGrammar.SelectParticle(sample, spec)));
                foreach (string sample in frSamples)
                    foreach (string spec in frSpecs)
                        Assert.That(DescriptionGrammarEvaluator.EvaluateFrenchElision(sample, spec), Is.EqualTo(FrenchGrammar.SelectElision(sample, spec)));
            }
            finally
            {
                DescriptionGrammarEvaluator.ExternalProvider = saved;
            }
        }

        [Test]
        public void EditorAutoWire_AutomaticallyEnforcesDescriptionGate6AndGate4WithZeroProjectGlue()
        {
            Assert.That(DescriptionGrammarEvaluator.ExternalProvider, Is.Not.Null, "DescriptionLocalizationAutoWire must bind single-source linguistics on Editor load.");

            string dir = Path.Combine(Path.GetTempPath(), "ze-desc-autowire-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            LocalizationTableAsset skillAsset = null, uiAsset = null;
            LocalizationProjectManifestAsset manifest = null;
            try
            {
                string skillCsv = Path.Combine(dir, "Skills.csv");
                string uiCsv = Path.Combine(dir, "UI_Content.csv");
                File.WriteAllText(skillCsv, "Field,Default,en-US\nSlash,造成 {0} 点伤害并施加 {buff:Bleed},Deals {0} damage\n", new UTF8Encoding(false));
                File.WriteAllText(uiCsv, "Field,Default,en-US\nOtherKey,测试,Test\n", new UTF8Encoding(false));

                skillAsset = ScriptableObject.CreateInstance<LocalizationTableAsset>();
                uiAsset = ScriptableObject.CreateInstance<LocalizationTableAsset>();
                manifest = ScriptableObject.CreateInstance<LocalizationProjectManifestAsset>();
                manifest.Configure("zh-CN", new[] { "zh-CN", "en-US" }, null, null, new[]
                {
                    new TableManifestBinding { TableId = "Skills", Role = LocalizationTableRole.GameplayDescription, SourceCsvPath = skillCsv, TargetAsset = skillAsset },
                    new TableManifestBinding { TableId = "UI_Content", Role = LocalizationTableRole.UiLabel, SourceCsvPath = uiCsv, TargetAsset = uiAsset }
                });
                LocalizationTableCompiler.CompileAll(manifest, dir);

                // ZERO manual registration calls! Auto-wire must trigger both Gate 6 (missing-semantic-ref) and Gate 4 (required-key-missing)
                LocalizationAuditService.ClearRegistrations();
                var report = LocalizationAuditService.RunAudit(manifest, dir);
                Assert.That(report.Findings.Any(f => f.GateId == LocalizationAuditGateId.PlaceholderAndSemantic && f.RuleCode == "missing-semantic-ref" && f.EntryKey == "Slash"), Is.True);
                Assert.That(report.Findings.Any(f => f.GateId == LocalizationAuditGateId.RequiredKeyContract && f.RuleCode == "required-key-missing" && f.EntryKey == DescriptionLabelKeys.SectionGlossary), Is.True);
                Assert.That(report.Findings.Any(f => f.GateId == LocalizationAuditGateId.RequiredKeyContract && f.EntryKey == DescriptionLabelKeys.AbilityConditionInstant), Is.False,
                    "Optional ability condition keys must NOT expand Gate 4 required-key enforcement on existing host tables.");
            }
            finally
            {
                if (skillAsset != null) Object.DestroyImmediate(skillAsset);
                if (uiAsset != null) Object.DestroyImmediate(uiAsset);
                if (manifest != null) Object.DestroyImmediate(manifest);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
