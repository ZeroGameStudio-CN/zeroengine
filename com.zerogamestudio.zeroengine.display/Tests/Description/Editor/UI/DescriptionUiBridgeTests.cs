using NUnit.Framework;
using TMPro;
using UnityEngine;
using ZeroEngine.UI;

namespace ZeroEngine.Description.Unity.UI.Tests
{
    public sealed class DescriptionUiBridgeTests
    {
        private DescriptionThemeAsset _theme;
        private DescriptionLayoutAsset _layout;
        private GameObject _canvasGo;
        private TextMeshProUGUI _styleText;

        [SetUp]
        public void SetUp()
        {
            _theme = DescriptionThemeAsset.CreateRuntimeDefault();
            _layout = DescriptionLayoutAsset.CreateRuntimeDefault();
            _canvasGo = new GameObject("BridgeCanvas", typeof(RectTransform), typeof(Canvas));
            var textGo = new GameObject("Style", typeof(RectTransform), typeof(TextMeshProUGUI));
            textGo.transform.SetParent(_canvasGo.transform, false);
            _styleText = textGo.GetComponent<TextMeshProUGUI>();
            _styleText.fontSize = 20f;
            _styleText.color = Color.white;
        }

        [TearDown]
        public void TearDown()
        {
            if (_canvasGo) Object.DestroyImmediate(_canvasGo);
            if (_theme) Object.DestroyImmediate(_theme);
            if (_layout) Object.DestroyImmediate(_layout);
            InlineChrome.ReleaseUnusedResources();
        }

        [Test]
        public void ThemeFactory_ResolvesSevenSemanticPurposesAndDynamicRolePills()
        {
            var inlineTheme = DescriptionUiThemeFactory.BuildInlineTheme(_theme);
            var risk = inlineTheme.ResolvePillStyle(DescriptionPillStyleIds.MandatoryRisk);
            var warn = inlineTheme.ResolvePillStyle(DescriptionPillStyleIds.RuleWarning);
            var trueDmg = inlineTheme.ResolvePillStyle(DescriptionPillStyleIds.ForRole("semantic.damage.true"));
            var lightning = inlineTheme.ResolvePillStyle(DescriptionPillStyleIds.ForRole("semantic.damage.lightning"));

            Assert.That(risk.FillColor, Is.Not.EqualTo(warn.FillColor));
            Assert.That(trueDmg.BorderColor, Is.Not.EqualTo(lightning.BorderColor),
                "Dynamic ze-role:* pill resolution should derive distinct border hues per semantic role.");
        }

        [Test]
        public void Adapter_BindsStructuredPresentationToCompanionViewWithInlineChrome()
        {
            var inlineTheme = DescriptionUiThemeFactory.BuildInlineTheme(_theme);
            var writer = ZeroEngineUiInlineWriter.Shared;
            var doc = new DescriptionDocument(
                new DescriptionHeader("双刃·改"),
                new[] { new DescriptionChip("risk", "SelfHarm", "注意：自伤", "semantic.risk", ChipVisualState.Warning) },
                new[] { new InlineSpan(InlineSpanKind.Plain, "攻击命中施加[易伤]。") },
                new[]
                {
                    new DescriptionSection("dmg", SectionVisibility.Expanded, "伤害拆解", "semantic.mechanic",
                        rows: new[] { new DescriptionRow("普攻 (雷电)", "113.9", "semantic.damage.lightning", "value.positive", "(3段 · 削韧 11)") },
                        categoryId: SectionCategoryIds.ActionBreakdown)
                },
                new[]
                {
                    new GlossaryEntry(new SemanticRef("damage", "Lightning"), "雷电", "semantic.damage.lightning",
                        new[] { new InlineSpan(InlineSpanKind.Plain, "受法术强度加成。") })
                },
                DependencySet.Empty,
                new DescriptionDiagnostic[0],
                canExpand: true);

            var sumProj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateActionRoguelikeSummary());
            var detProj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateLootArpgFull());
            var pres = DescriptionRichTextComposer.Compose(sumProj, detProj, _theme, _layout, writer, new DescriptionPresentationSlots
            {
                GlossarySectionTitle = "术语"
            });

            Assert.That(InlineMarkup.ContainsPills(pres.SummaryMarkup), Is.True);
            Assert.That(InlineMarkup.ContainsDividers(pres.DetailsMarkup), Is.True);
            Assert.That(InlineMarkup.ContainsPills(pres.DetailsMarkup), Is.True);

            var companion = DescriptionCompanionView.Create(null, _styleText, (RectTransform)_canvasGo.transform);
            DescriptionUiCardAdapter.BindCompanionCard(companion, pres, _theme, _layout, inlineTheme, new Vector2(1280f, 720f));
            Assert.That(companion.Surface.gameObject.activeSelf, Is.True);
            Assert.That(InlineChrome.GetBinding(companion.Body), Is.Not.Null);
            Object.DestroyImmediate(companion.gameObject);
        }

        [Test]
        public void AbilityCardComposer_WithZeroEngineUiInlineWriter_EmitsNativePillsAndDividers()
        {
            var pres = AbilityCardRichTextComposer.Compose(new AbilityCardComposeInput
            {
                TitleMarkup = "傲慢之血 II",
                StatModifiersMarkup = "-20% 生命上限",
                LocaleCode = "zh-CN",
                Sections = new[]
                {
                    new AbilityCardSectionSpec
                    {
                        Title = "技能",
                        Metadata = new AbilityMetadataSpec(
                            cooldownSeconds: 10f,
                            activationCost: 40f,
                            castConditions: AbilityCastConditionFlags.Instant | AbilityCastConditionFlags.UsableWhileStunned),
                        RawBodyFallback = "获得5秒霸体。"
                    },
                    new AbilityCardSectionSpec
                    {
                        Title = "被动",
                        RawBodyFallback = "获得自负。"
                    }
                }
            }, _theme, _layout, ZeroEngineUiInlineWriter.Shared);

            Assert.That(InlineMarkup.ContainsDividers(pres.SummaryMarkup), Is.True);
            Assert.That(InlineMarkup.ContainsPills(pres.SummaryMarkup), Is.True);
            Assert.That(pres.SummaryMarkup, Does.Contain("瞬发"));
            Assert.That(pres.SummaryMarkup, Does.Contain("受击可放"));
        }
    }
}
