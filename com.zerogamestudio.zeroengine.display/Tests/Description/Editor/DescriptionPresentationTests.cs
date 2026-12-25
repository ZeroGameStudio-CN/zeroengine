using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;
using ZeroEngine.Description.Unity;

namespace ZeroEngine.Description.Tests
{
    public sealed class DescriptionPresentationTests
    {
        private DescriptionThemeAsset _theme;
        private DescriptionLayoutAsset _layout;

        [SetUp]
        public void SetUp()
        {
            _theme = DescriptionThemeAsset.CreateRuntimeDefault();
            _layout = DescriptionLayoutAsset.CreateRuntimeDefault();
        }

        [TearDown]
        public void TearDown()
        {
            if (_theme) Object.DestroyImmediate(_theme);
            if (_layout) Object.DestroyImmediate(_layout);
        }

        [Test]
        public void Theme_SeparatesMandatoryRiskFromRuleWarningAndDerivesRolePills()
        {
            var risk = _theme.ResolvePillStyle(DescriptionPillStyleIds.MandatoryRisk);
            var warn = _theme.ResolvePillStyle(DescriptionPillStyleIds.RuleWarning);
            var rule = _theme.ResolvePillStyle(DescriptionPillStyleIds.Rule);

            Assert.That(risk.FillColor, Is.Not.EqualTo(warn.FillColor));
            Assert.That(risk.BorderColor.r, Is.GreaterThan(0.85f));
            Assert.That(warn.BorderColor.g, Is.GreaterThan(risk.BorderColor.g), "RuleWarning should be amber while MandatoryRisk is crimson.");
            Assert.That(rule.BorderColor.a, Is.LessThan(warn.BorderColor.a), "Ordinary rule pills should have lower border contrast than warnings.");

            Assert.That(_theme.TryDeriveRolePillStyle("semantic.damage.true", out var trueDmgPill), Is.True);
            Assert.That(trueDmgPill.BorderColor.r, Is.GreaterThan(0.85f));
            Assert.That(trueDmgPill.BorderColor.g, Is.GreaterThan(0.65f), "True damage pill border should harmonize with gold role.");
        }

        [Test]
        public void Composer_PlacesMandatoryRiskAboveSeriesAndTightensStatGap()
        {
            var doc = new DescriptionDocument(
                new DescriptionHeader("强化：出血", "rarity.epic"),
                new[]
                {
                    new DescriptionChip("risk", "Death", "注意：致死", "semantic.risk", ChipVisualState.Warning)
                },
                new[] { new InlineSpan(InlineSpanKind.Plain, "插件：受到物理伤害时会向自身施加1层[流血-自我]，最多6 次。") },
                new DescriptionSection[0],
                new GlossaryEntry[0],
                DependencySet.Empty,
                new DescriptionDiagnostic[0],
                canExpand: false);
            var proj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateActionRoguelikeSummary());

            var slots = new DescriptionPresentationSlots
            {
                SeriesLinesMarkup = "[血液] +40",
                NonRiskNoticeLines = new[] { "拥有专属词缀" },
                StatModifiersMarkup = "+35 法术强度"
            };

            var pres = DescriptionRichTextComposer.Compose(proj, null, _theme, _layout, null, slots);

            int riskIdx = pres.SummaryMarkup.IndexOf("注意：致死");
            int seriesIdx = pres.SummaryMarkup.IndexOf("[血液] +40");
            Assert.That(riskIdx, Is.GreaterThanOrEqualTo(0));
            Assert.That(seriesIdx, Is.GreaterThan(riskIdx), "MandatoryRisk must appear ABOVE series progress when TopBeforeMetadata is active.");
            Assert.That(pres.SummaryMarkup, Does.Contain("<size=82%>").And.Contain("拥有专属词缀"), "Non-risk notices should be demoted.");
            Assert.That(pres.SummaryMarkup, Does.Contain("<size=34%> \n</size>"), "Stat-to-body gap should use tight micro-spacer instead of full empty line.");
            Assert.That(pres.SummaryMarkup, Does.Contain("<nobr>6 次。</nobr>"), "Short trailing CJK number+unit should not orphan.");
        }

        [Test]
        public void Composer_MergesSubtleInlineTagsIntoBuffTelemetryRow()
        {
            var doc = new DescriptionDocument(
                new DescriptionHeader("流血", "semantic.debuff"),
                new[] { new DescriptionChip("scaling", "AttackDamage", "攻击加成", "semantic.scaling.attack") },
                new[] { new InlineSpan(InlineSpanKind.Plain, "每层使携带者受到流血伤害。") },
                new DescriptionSection[0],
                new GlossaryEntry[0],
                DependencySet.Empty,
                new DescriptionDiagnostic[0],
                canExpand: false);
            var proj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateActionRoguelikeSummary());

            var slots = new DescriptionPresentationSlots
            {
                TelemetryInnerMarkup = "3/3 | 2.9/3秒"
            };

            var pres = DescriptionRichTextComposer.Compose(proj, null, _theme, _layout, null, slots);
            string firstLine = pres.SummaryMarkup.Split('\n')[0];
            Assert.That(firstLine, Does.Contain("3/3 | 2.9/3秒").And.Contain("攻击加成"),
                "InlineText scaling tag should merge directly onto the telemetry row.");
        }

        [Test]
        public void DetailFormatter_SeparatesBreakdownBuildSourcesAndGlossaryWithoutSize84Protocol()
        {
            var breakdownSection = new DescriptionSection(
                "damage-breakdown",
                SectionVisibility.Expanded,
                "伤害拆解",
                "semantic.mechanic",
                rows: new[]
                {
                    new DescriptionRow("普攻 (雷电)", "82.9~113.9", "semantic.damage.lightning", "value.positive", "(3段 · 峰值 5+法术强度 72.6×150% · 削韧 11)")
                },
                priority: 1,
                categoryId: SectionCategoryIds.ActionBreakdown);

            var buildSection = new DescriptionSection(
                "build-relations",
                SectionVisibility.Expanded,
                "构筑来源",
                "semantic.tag",
                rows: new[]
                {
                    new DescriptionRow("飞刃", "双刃·改", "semantic.tag", "value.neutral")
                },
                priority: 2,
                categoryId: SectionCategoryIds.BuildSources);

            var glossaryEntry = new GlossaryEntry(
                new SemanticRef("damage", "True"),
                "Wahrer Schaden",
                "semantic.damage.true",
                new[] { new InlineSpan(InlineSpanKind.Plain, "Skaliert mit ANG & ZK; <noparse>[Literal]</noparse>") });

            var doc = new DescriptionDocument(
                new DescriptionHeader("双刃·改"),
                new DescriptionChip[0],
                new[] { new InlineSpan(InlineSpanKind.Plain, "summary") },
                new[] { breakdownSection, buildSection },
                new[] { glossaryEntry },
                DependencySet.Empty,
                new DescriptionDiagnostic[0],
                canExpand: true);
            var proj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateLootArpgFull());

            var slots = new DescriptionPresentationSlots
            {
                GlossarySectionTitle = "术语"
            };

            string details = DescriptionDetailMarkupFormatter.Format(proj, _theme, _layout, null, slots);

            Assert.That(details, Does.Not.Contain("<size=84%>"), "Must emit structured markup directly without legacy <size=84%> reverse-parse protocol.");
            Assert.That(details, Does.Contain("伤害拆解").And.Contain("构筑来源").And.Contain("术语"));
            Assert.That(details, Does.Contain("82.9~113.9"));
            Assert.That(details, Does.Contain("\n<indent=14><size=78%>").And.Contain("3段 · 峰值 5+法术强度 72.6×150% · 削韧 11"),
                "Long formula secondary text should break cleanly onto an indented muted second line with outer parens stripped.");
            Assert.That(details, Does.Contain("飞刃").And.Contain(" ← ").And.Contain("双刃·改"));
            Assert.That(details, Does.Not.Contain("·</color> <color=#EEF2F7>飞刃"),
                "Build sources must NOT share the red combat attack bullet.");
            Assert.That(details, Does.Contain("<noparse>[Literal]</noparse>"),
                "Literal <noparse> spans must pass through intact.");
        }

        [Test]
        public void PreventShortUnitOrphans_PreservesNoParseAndExistingTags()
        {
            string input = "命中 6 次。 <noparse>保留 6 次。</noparse> <nobr>3 秒</nobr>";
            string output = DescriptionMarkupRenderer.PreventShortUnitOrphans(input);
            Assert.That(output, Is.EqualTo("命中 <nobr>6 次。</nobr> <noparse>保留 6 次。</noparse> <nobr>3 秒</nobr>"));
        }

        [Test]
        public void PreventShortUnitOrphans_HandlesEuropeanShortUnitsWithoutBreakingWords()
        {
            string input = "Lasts 3 s. Deals 25 % bonus for 10 ms at 2× speed across 5 stacks.";
            string output = DescriptionMarkupRenderer.PreventShortUnitOrphans(input);
            Assert.That(output, Does.Contain("<nobr>3 s.</nobr>"));
            Assert.That(output, Does.Contain("<nobr>25 %</nobr>"));
            Assert.That(output, Does.Contain("<nobr>10 ms</nobr>"));
            Assert.That(output, Does.Contain("<nobr>2×</nobr>"));
            Assert.That(output, Does.Contain("5 stacks."), "Full words like 'stacks' must not be falsely matched as 's'.");
        }

        [Test]
        public void DetailFormatter_AutoResolvesBuiltInGlossaryTitleAndLocalizedHitsCountFromLocaleCode()
        {
            var keyDiff = new DescriptionSection(
                "diff", SectionVisibility.Expanded, "關鍵變化", "section.header",
                rows: new[]
                {
                    new DescriptionRow("Damage", "10", "semantic.stat", "value.neutral"),
                    new DescriptionRow("Damage", "20", "semantic.stat", "value.neutral"),
                    new DescriptionRow("Damage", "30", "semantic.stat", "value.neutral")
                },
                categoryId: SectionCategoryIds.KeyDifference);
            var glossary = new GlossaryEntry(
                new SemanticRef("buff", "Bleed"),
                "流血",
                "semantic.debuff",
                new[] { new InlineSpan(InlineSpanKind.Plain, "持續造成傷害") });
            var doc = new DescriptionDocument(
                new DescriptionHeader("Test"),
                new DescriptionChip[0],
                new[] { new InlineSpan(InlineSpanKind.Plain, "Summary") },
                new[] { keyDiff },
                new[] { glossary },
                DependencySet.Empty,
                new DescriptionDiagnostic[0],
                canExpand: true);
            var proj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateActionRoguelikeDetailedNumbers());

            string twMarkup = DescriptionDetailMarkupFormatter.Format(
                proj, _theme, _layout, null,
                new DescriptionPresentationSlots { LocaleCode = "zh-TW", GroupKeyDiffRows = true });
            Assert.That(twMarkup, Does.Contain("術語"));
            Assert.That(twMarkup, Does.Contain("3段"));

            string ruMarkup = DescriptionDetailMarkupFormatter.Format(
                proj, _theme, _layout, null,
                new DescriptionPresentationSlots { LocaleCode = "ru-RU", GroupKeyDiffRows = true });
            Assert.That(ruMarkup, Does.Contain("Термины"));
            Assert.That(ruMarkup, Does.Contain("3 удара"));
        }
    }
}
