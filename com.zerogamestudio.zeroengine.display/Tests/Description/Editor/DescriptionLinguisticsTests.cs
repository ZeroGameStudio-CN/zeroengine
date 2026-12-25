using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NUnit.Framework;

namespace ZeroEngine.Description.Tests
{
    public sealed class DescriptionLinguisticsTests
    {
        private sealed class MapNamespaceHandler : ISemanticNamespaceHandler
        {
            private readonly Dictionary<string, Dictionary<string, string>> _namesByLocale;

            public MapNamespaceHandler(string ns, Dictionary<string, Dictionary<string, string>> namesByLocale)
            {
                Namespace = ns;
                _namesByLocale = namesByLocale;
            }

            public string Namespace { get; }

            public bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution)
            {
                if (_namesByLocale.TryGetValue(reference.Id, out var locales))
                {
                    string loc = context?.LocaleCode ?? "en-US";
                    if (!locales.TryGetValue(loc, out string name))
                        locales.TryGetValue("en-US", out name);
                    resolution = new SemanticReferenceResolution(reference, name ?? reference.Id, "semantic.debuff", wrapInBrackets: true);
                    return true;
                }
                resolution = null;
                return false;
            }
        }

        private sealed class FakeInputResolver : IInputHintResolver
        {
            private readonly Dictionary<string, string> _map;
            public FakeInputResolver(Dictionary<string, string> map) { _map = map; }
            public bool TryResolveInputHint(string actionId, IDescriptionResolveContext context, out string displayText) =>
                _map.TryGetValue(actionId, out displayText);
        }

        private sealed class FakeTemplateSource : ITemplateSource
        {
            private readonly Dictionary<string, string> _entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public void Add(string table, string key, string locale, string value) => _entries[$"{table}|{key}|{locale}"] = value;
            public bool TryGetTemplate(string tableId, string entryKey, string localeCode, out string template) =>
                _entries.TryGetValue($"{tableId}|{entryKey}|{localeCode}", out template);
        }

        private static DescriptionRegistry CreateRegistry()
        {
            var reg = new DescriptionRegistry();
            reg.RegisterNamespace(new MapNamespaceHandler("buff", new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Bleed"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["zh-CN"] = "流血",
                    ["en-US"] = "Bleed",
                    ["ko-KR"] = "출혈",
                    ["fr-FR"] = "Saignement",
                    ["ru-RU"] = "Кровотечение"
                },
                ["Burn"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["zh-CN"] = "燃烧",
                    ["en-US"] = "Burn",
                    ["ko-KR"] = "연소",
                    ["fr-FR"] = "Embrasement",
                    ["ru-RU"] = "Горение"
                },
                ["Stun"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["zh-CN"] = "眩晕",
                    ["en-US"] = "Stun",
                    ["ko-KR"] = "기절",
                    ["fr-FR"] = "Étourdissement"
                },
                ["Axe"] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["en-US"] = "Axe",
                    ["fr-FR"] = "Hache" // Aspirated h -> NO elision!
                }
            }));
            return reg;
        }

        [Test]
        public void KoreanParticles_ResolveDynamicallyFromAdjacentSemanticRefs()
        {
            var engine = new DescriptionEngine(CreateRegistry());
            var ctx = new DescriptionResolveContext { LocaleCode = "ko-KR" };

            var bleedPlan = engine.Compile("{buff:Bleed}{ko:을/를} 부여하고 {buff:Bleed}{ko:으로/로} 피해를 줍니다.");
            var burnPlan = engine.Compile("{buff:Burn}{ko:을/를} 부여하고 {buff:Burn}{ko:이/가} 중첩됩니다.");

            string bleedText = DescriptionEngine.FlattenSpans(engine.Resolve(bleedPlan, ctx).Spans);
            string burnText = DescriptionEngine.FlattenSpans(engine.Resolve(burnPlan, ctx).Spans);

            Assert.That(bleedText, Is.EqualTo("[출혈]을 부여하고 [출혈]로 피해를 줍니다."));
            Assert.That(burnText, Is.EqualTo("[연소]를 부여하고 [연소]가 중첩됩니다."));
        }

        [Test]
        public void FrenchElision_ResolvesDynamicallyForVowelsConsonantsAndAspiratedH()
        {
            var engine = new DescriptionEngine(CreateRegistry());
            var ctx = new DescriptionResolveContext { LocaleCode = "fr-FR" };

            string vowel = DescriptionEngine.FlattenSpans(
                engine.Resolve(engine.Compile("Inflige des dégâts {fr:de}{buff:Burn} et {fr:de}{buff:Stun}."), ctx).Spans);
            string consonant = DescriptionEngine.FlattenSpans(
                engine.Resolve(engine.Compile("Inflige des dégâts {fr:de}{buff:Bleed}."), ctx).Spans);
            string aspiratedH = DescriptionEngine.FlattenSpans(
                engine.Resolve(engine.Compile("Coup {fr:de}{buff:Axe}."), ctx).Spans);

            Assert.That(vowel, Is.EqualTo("Inflige des dégâts d'[Embrasement] et d'[Étourdissement]."));
            Assert.That(consonant, Is.EqualTo("Inflige des dégâts de [Saignement]."));
            Assert.That(aspiratedH, Is.EqualTo("Coup de [Hache]."));
        }

        [Test]
        public void CldrPlurals_ResolveAcrossEnglishFrenchRussianAndNestedSemanticRefs()
        {
            var engine = new DescriptionEngine(CreateRegistry());

            var enPlan = engine.Compile("Applies {plural:0|one=# stack of {buff:Bleed}|other=# stacks of {buff:Bleed}}.");
            Assert.That(
                DescriptionEngine.FlattenSpans(engine.Resolve(enPlan, new DescriptionResolveContext { LocaleCode = "en-US", PositionalArguments = new object[] { 1 } }).Spans),
                Is.EqualTo("Applies 1 stack of [Bleed]."));
            Assert.That(
                DescriptionEngine.FlattenSpans(engine.Resolve(enPlan, new DescriptionResolveContext { LocaleCode = "en-US", PositionalArguments = new object[] { 3 } }).Spans),
                Is.EqualTo("Applies 3 stacks of [Bleed]."));

            var ruPlan = engine.Compile("{plural:0|one=# удар|few=# удара|many=# ударов|other=# удара}");
            Assert.That(
                DescriptionEngine.FlattenSpans(engine.Resolve(ruPlan, new DescriptionResolveContext { LocaleCode = "ru-RU", PositionalArguments = new object[] { 1 } }).Spans),
                Is.EqualTo("1 удар"));
            Assert.That(
                DescriptionEngine.FlattenSpans(engine.Resolve(ruPlan, new DescriptionResolveContext { LocaleCode = "ru-RU", PositionalArguments = new object[] { 3 } }).Spans),
                Is.EqualTo("3 удара"));
            Assert.That(
                DescriptionEngine.FlattenSpans(engine.Resolve(ruPlan, new DescriptionResolveContext { LocaleCode = "ru-RU", PositionalArguments = new object[] { 12 } }).Spans),
                Is.EqualTo("12 ударов"));
        }

        [Test]
        public void InputHintSlot_UsesBoundResolverOrFallsBackCleanly()
        {
            var reg = CreateRegistry();
            var engine = new DescriptionEngine(reg);
            var plan = engine.Compile("Hold {input:expand|fallback=[Alt]} for details");

            string fallbackText = DescriptionEngine.FlattenSpans(
                engine.Resolve(plan, new DescriptionResolveContext { LocaleCode = "en-US" }).Spans);
            Assert.That(fallbackText, Is.EqualTo("Hold [Alt] for details"));

            reg.InputHintResolver = new FakeInputResolver(new Dictionary<string, string> { ["expand"] = "[LB]" });
            var resolved = engine.Resolve(plan, new DescriptionResolveContext { LocaleCode = "en-US" });
            Assert.That(DescriptionEngine.FlattenSpans(resolved.Spans), Is.EqualTo("Hold [LB] for details"));
            Assert.That(resolved.Dependencies.Contains(new DependencyKey("input", "expand")), Is.True);
        }

        [Test]
        public void TemplateValidator_AllowsLocaleGrammarAndPluralParityWithoutFalsePositives()
        {
            var reg = CreateRegistry();
            var issues = DescriptionTemplateValidator.ValidateEntryAcrossLocales(
                "Skill_Slash",
                "施加 {0} 层 {buff:Bleed}。",
                new Dictionary<string, string>
                {
                    ["en-US"] = "Applies {plural:0|one=# stack|other=# stacks} of {buff:Bleed}.",
                    ["ko-KR"] = "{buff:Bleed}{ko:을/를} {0}회 부여합니다.",
                    ["fr-FR"] = "Applique {0} cumul {fr:de}{buff:Bleed}.",
                    ["ru-RU"] = "Накладывает {plural:0|one=# заряд|few=# заряда|many=# зарядов|other=# заряда} {buff:Bleed|text=кровотечения}."
                },
                reg);

            Assert.That(issues.Where(d => d.Severity == DescriptionDiagnosticSeverity.Error), Is.Empty,
                string.Join("\n", issues.Select(i => i.ToString())));

            // Invalid Korean particle spec MUST still be caught as an error!
            var badIssues = DescriptionTemplateValidator.ValidateEntryAcrossLocales(
                "Skill_BadKo",
                "施加 {buff:Bleed}",
                new Dictionary<string, string> { ["ko-KR"] = "{buff:Bleed}{ko:invalid}" },
                reg);
            Assert.That(badIssues.Any(d => d.Code == "invalid-grammar-directive"), Is.True);
        }

        [Test]
        public void LabelCatalog_ProvidesAll14Locales_SeparatesZhTw_AndHonorsHostOverride()
        {
            foreach (string key in DescriptionLabelKeys.AllRequiredKeys)
            {
                foreach (string loc in DescriptionLabelCatalog.SupportedBuiltInLocales)
                {
                    string val = DescriptionLabelCatalog.Resolve(key, loc);
                    Assert.That(val, Is.Not.Null.And.Not.Empty, $"Missing built-in default for {key} [{loc}]");
                    Assert.That(val, Is.Not.EqualTo(key), $"Unresolved key echoed for {key} [{loc}]");
                }
            }

            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.SectionGlossary, "zh-CN"), Is.EqualTo("术语"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.SectionGlossary, "zh-TW"), Is.EqualTo("術語"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.SectionGlossary, "zh-Hant-HK"), Is.EqualTo("術語"));

            // Locale-aware duration and formula formatting (no hardcoded "s" or "[Formula: ...]")
            Assert.That(DescriptionLabelCatalog.FormatDuration(3.5, "zh-CN", CultureInfo.InvariantCulture), Is.EqualTo("3.5秒"));
            Assert.That(DescriptionLabelCatalog.FormatDuration(3.5, "ko-KR", CultureInfo.InvariantCulture), Is.EqualTo("3.5초"));
            Assert.That(DescriptionLabelCatalog.FormatDuration(3.5, "ru-RU", CultureInfo.InvariantCulture), Is.EqualTo("3.5 с"));
            Assert.That(DescriptionLabelCatalog.FormatFormulaTag("ATK * 1.2", "zh-CN"), Is.EqualTo("[公式: ATK * 1.2]"));
            Assert.That(DescriptionLabelCatalog.FormatFormulaTag("ATK * 1.2", "ja-JP"), Is.EqualTo("[数式: ATK * 1.2]"));
            Assert.That(DescriptionLabelCatalog.FormatFormulaTag("ATK * 1.2", "fr-FR"), Is.EqualTo("[Formule : ATK * 1.2]"));

            // Host override takes precedence
            var host = new FakeTemplateSource();
            host.Add("UI_Content", DescriptionLabelKeys.SectionGlossary, "en-US", "Codex");
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.SectionGlossary, "en-US", host), Is.EqualTo("Codex"));

            // Localized pluralized hits count formatting
            Assert.That(DescriptionLabelCatalog.FormatHitsCount(3, "zh-CN"), Is.EqualTo("3段"));
            Assert.That(DescriptionLabelCatalog.FormatHitsCount(1, "en-US"), Is.EqualTo("1 hit"));
            Assert.That(DescriptionLabelCatalog.FormatHitsCount(3, "en-US"), Is.EqualTo("3 hits"));
            Assert.That(DescriptionLabelCatalog.FormatHitsCount(3, "ru-RU"), Is.EqualTo("3 удара"));
            Assert.That(DescriptionLabelCatalog.FormatHitsCount(5, "ru-RU"), Is.EqualTo("5 ударов"));
        }

        [Test]
        public void Validator_EnforcesPluralOtherBranchAndInputHintParity()
        {
            var reg = CreateRegistry();
            var missingOther = DescriptionCompiler.Compile("{plural:0|one=# hit}", reg);
            Assert.That(missingOther.Diagnostics.Any(d => d.Code == "missing-plural-other-branch"), Is.True);

            var inputIssues = DescriptionTemplateValidator.ValidateEntryAcrossLocales(
                "DescDisclosure_Expand",
                "按住 {input:expand|fallback=[Alt]} 查看详情",
                new Dictionary<string, string>
                {
                    ["en-US"] = "Hold [Alt] for details", // Dropped {input:expand}!
                    ["fr-FR"] = "Maintenir {input:expand|fallback=[Alt]} et {input:extra|fallback=[Tab]}"
                },
                reg);

            Assert.That(inputIssues.Any(d => d.Code == "missing-input-hint" && d.Source.Contains("en-US")), Is.True);
            Assert.That(inputIssues.Any(d => d.Code == "unexpected-input-hint" && d.Source.Contains("fr-FR")), Is.True);
        }
    }
}
