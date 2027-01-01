using System;
using System.Collections.Generic;
using System.Globalization;
using NUnit.Framework;

namespace ZeroEngine.Description.Tests
{
    [TestFixture]
    public sealed class AbilityMetadataProjectorTests
    {
        private sealed class FakeTemplateSource : ITemplateSource
        {
            private readonly Dictionary<string, string> _entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public void Add(string tableId, string key, string locale, string value) =>
                _entries[$"{tableId}|{key}|{locale}"] = value;

            public bool TryGetTemplate(string tableId, string entryKey, string localeCode, out string template) =>
                _entries.TryGetValue($"{tableId}|{entryKey}|{localeCode}", out template);
        }

        [Test]
        public void StandardAbility_EmitsOnlyCooldownAndCost_WithoutConditionNoise()
        {
            var spec = new AbilityMetadataSpec(
                cooldownSeconds: 3f,
                alternateCooldownSeconds: 3f,
                activationCost: 20f,
                castConditions: AbilityCastConditionFlags.None,
                resourceDisplayName: "血液能量");

            var items = AbilityMetadataProjector.Project(spec, "zh-CN");

            Assert.That(items.Count, Is.EqualTo(2));
            Assert.That(items[0].Kind, Is.EqualTo(AbilityMetricKind.Cooldown));
            Assert.That(items[0].PlainText, Is.EqualTo("冷却 3秒"));
            Assert.That(items[1].Kind, Is.EqualTo(AbilityMetricKind.ActivationCost));
            Assert.That(items[1].PlainText, Is.EqualTo("消耗 20 血液能量"));
        }

        [Test]
        public void InstantActionCancelWithoutStun_EmitsCompactInstantTagOnly()
        {
            var spec = new AbilityMetadataSpec(
                cooldownSeconds: 4f,
                alternateCooldownSeconds: 4f,
                castConditions: AbilityCastConditionFlags.Instant | AbilityCastConditionFlags.ActionCancel);

            var items = AbilityMetadataProjector.Project(spec, "zh-CN");

            Assert.That(items.Count, Is.EqualTo(2));
            Assert.That(items[0].PlainText, Is.EqualTo("冷却 4秒"));
            Assert.That(items[1].Kind, Is.EqualTo(AbilityMetricKind.CastCondition));
            Assert.That(items[1].Key, Is.EqualTo("condition.instant"));
            Assert.That(items[1].PlainText, Is.EqualTo("瞬发"));
            Assert.That(items[1].IsHighlightCondition, Is.False);
        }

        [Test]
        public void InstantAndStunUsable_EmitsBothInstantAndStunTags_AndChipsPreserveResourceAndIconId()
        {
            var spec = new AbilityMetadataSpec(
                cooldownSeconds: 12f,
                alternateCooldownSeconds: 2f,
                activationCost: 80f,
                costPerSecond: 15f,
                castConditions: AbilityCastConditionFlags.Instant | AbilityCastConditionFlags.ActionCancel | AbilityCastConditionFlags.UsableWhileStunned,
                resourceDisplayName: "血液能量",
                resourceIconAnchor: "blood-energy",
                resourceIconSpace: "<space=1.05em>");

            var items = AbilityMetadataProjector.Project(spec, "zh-CN");

            Assert.That(items.Count, Is.EqualTo(6));
            Assert.That(items[0].PlainText, Is.EqualTo("冷却 12秒"));
            Assert.That(items[1].PlainText, Is.EqualTo("必杀期间冷却 2秒"));
            Assert.That(items[2].PlainText, Is.EqualTo("消耗 80 血液能量"));
            Assert.That(items[3].PlainText, Is.EqualTo("每秒消耗 15 血液能量"));
            Assert.That(items[4].PlainText, Is.EqualTo("瞬发"));
            Assert.That(items[5].PlainText, Is.EqualTo("受击可放"));
            Assert.That(items[5].IsHighlightCondition, Is.True);

            var chips = AbilityMetadataProjector.ToChips(items);
            Assert.That(chips.Count, Is.EqualTo(6));
            Assert.That(chips[2].IconId, Is.EqualTo("blood-energy"));
            Assert.That(chips[2].Label, Is.EqualTo("消耗 80 血液能量"));
            Assert.That(chips[5].State, Is.EqualTo(ChipVisualState.Highlighted));
            Assert.That(chips[5].SemanticRole, Is.EqualTo(AbilityMetadataProjector.RoleConditionHighlight));

            var doc = new DescriptionDocument(
                new DescriptionHeader("Test"),
                chips,
                Array.Empty<InlineSpan>(),
                Array.Empty<DescriptionSection>(),
                Array.Empty<GlossaryEntry>(),
                DependencySet.Empty,
                Array.Empty<DescriptionDiagnostic>(),
                canExpand: false);
            var fullProj = DescriptionViewProjection.Apply(doc, DescriptionPresentationPolicy.CreateLootArpgFull());
            Assert.That(fullProj.Chips.Count, Is.EqualTo(6), "Full detail policy must admit ability-meta chips.");

            var style = new AbilityMetricMarkupStyle("#A8B4C4", "#FFFFFF", "#7CE2B0", "#FFB86C");
            string markup = AbilityMetadataProjector.FormatInlineTmpMetrics(items, style);
            Assert.That(markup, Does.Contain("<link=\"blood-energy\">消耗</link><space=1.05em> <color=#FFFFFF><b>80</b></color>"));
            Assert.That(markup, Does.Not.Contain("80</b></color> 血液能量"));
            Assert.That(markup, Does.Contain("<color=#7CE2B0>瞬发</color>"));
            Assert.That(markup, Does.Contain("<color=#FFB86C>受击可放</color>"));
            Assert.That(markup, Does.Contain("· "));
        }

        [Test]
        public void NonCompactMode_PreservesActionCancelSeparately_AndHostFormattedPlaceholderOverrideWins()
        {
            var host = new FakeTemplateSource();
            host.Add("UI_Content", DescriptionLabelKeys.AbilityCooldown, "en-US", "CD {0:0.#}s");
            host.Add("UI_Content", DescriptionLabelKeys.AbilityCooldownDuringAlternate, "en-US", "Alt {0:Q}s");
            host.Add("UI_Content", DescriptionLabelKeys.AbilityConditionUsableWhileStunned, "en-US", "Break Stun");

            var spec = new AbilityMetadataSpec(
                cooldownSeconds: 6.25f,
                alternateCooldownSeconds: 2.5f,
                castConditions: AbilityCastConditionFlags.ActionCancel | AbilityCastConditionFlags.UsableWhileStunned,
                compactCastConditions: false);

            var items = AbilityMetadataProjector.Project(spec, "en-US", host, "UI_Content", CultureInfo.InvariantCulture);

            Assert.That(items.Count, Is.EqualTo(4));
            Assert.That(items[0].PlainText, Is.EqualTo("CD 6.3s"));
            Assert.That(items[1].PlainText, Is.EqualTo("Alt 2.5s"));
            Assert.That(items[2].PlainText, Is.EqualTo("Action Cancel"));
            Assert.That(items[3].PlainText, Is.EqualTo("Break Stun"));
        }

        [Test]
        public void DefaultStyle_NonFiniteFloats_AndInvalidTokens_DegradeSafely()
        {
            // Non-finite floats & IEEE tails
            var infSpec = new AbilityMetadataSpec(
                cooldownSeconds: float.PositiveInfinity,
                alternateCooldownSeconds: float.NegativeInfinity,
                activationCost: float.NaN,
                costPerSecond: 0.00001f);
            Assert.That(AbilityMetadataProjector.Project(infSpec, "zh-CN").Count, Is.EqualTo(0));

            var nanPrimarySpec = new AbilityMetadataSpec(
                cooldownSeconds: float.NaN,
                alternateCooldownSeconds: 1f / 3f);
            var nanItems = AbilityMetadataProjector.Project(nanPrimarySpec, "en-US");
            Assert.That(nanItems.Count, Is.EqualTo(1));
            Assert.That(nanItems[0].ValueText, Is.EqualTo("0.33"));

            // default(AbilityMetricMarkupStyle) must never emit <size=0%> or <color=>
            string defaultMarkup = AbilityMetadataProjector.FormatInlineTmpMetrics(nanItems, default);
            Assert.That(defaultMarkup, Does.Contain("<size=88%>"));
            Assert.That(defaultMarkup, Does.Not.Contain("<size=0%>"));
            Assert.That(defaultMarkup, Does.Not.Contain("<color=>"));

            // Injection & whitespace iconAnchor / bad hex
            var badAnchorSpec = new AbilityMetadataSpec(
                activationCost: 25f,
                resourceDisplayName: "Energy",
                resourceIconAnchor: "x\"><link=\"ze-pill:ze-risk\"");
            var badAnchorItems = AbilityMetadataProjector.Project(badAnchorSpec, "en-US");
            Assert.That(badAnchorItems[0].IconAnchor, Is.Null);
            Assert.That(badAnchorItems[0].Suffix, Is.EqualTo(" Energy"));

            var wsAnchorSpec = new AbilityMetadataSpec(
                activationCost: 25f,
                resourceDisplayName: "Energy",
                resourceIconAnchor: "   ");
            var wsItems = AbilityMetadataProjector.Project(wsAnchorSpec, "en-US");
            Assert.That(wsItems[0].IconAnchor, Is.Null);

            var badStyle = new AbilityMetricMarkupStyle("red\"><bad>", "not-hex");
            string sanitized = AbilityMetadataProjector.FormatInlineTmpMetrics(badAnchorItems, badStyle);
            Assert.That(sanitized, Does.Not.Contain("<bad>"));
            Assert.That(sanitized, Does.Contain("<color=#C8D0DC>"));
            Assert.That(sanitized, Does.Contain("<color=#FFFFFF>"));

            var subPrecisionItems = AbilityMetadataProjector.Project(
                new AbilityMetadataSpec(cooldownSeconds: 0.001f, activationCost: 0.004f), "en-US");
            Assert.That(subPrecisionItems, Is.Empty, "Sub-display-precision values must not round to '0'.");
        }

        [Test]
        public void All15BuiltInLocales_ResolveAllAbilityLabels_AndPreserveGate4RequiredKeyContract()
        {
            Assert.That(DescriptionLabelKeys.AllRequiredKeys.Length, Is.EqualTo(14),
                "Gate 4 AllRequiredKeys must stay at the backward-compatible 14 core keys on minor release 2.6.0.");
            Assert.That(DescriptionLabelKeys.AllBuiltInKeys.Length, Is.EqualTo(21));

            // Verify strict zh-CN vs zh-TW separation for new ability keys
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityCooldown, "zh-CN"), Is.EqualTo("冷却 {0}秒"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityCooldown, "zh-TW"), Is.EqualTo("冷卻 {0}秒"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityConditionInstant, "zh-CN"), Is.EqualTo("瞬发"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityConditionInstant, "zh-TW"), Is.EqualTo("瞬發"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityConditionUsableWhileStunned, "zh-CN"), Is.EqualTo("受击可放"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityConditionUsableWhileStunned, "zh-TW"), Is.EqualTo("受擊可放"));
            Assert.That(DescriptionLabelCatalog.Resolve(DescriptionLabelKeys.AbilityConditionUsableWhileStunned, "en-US"), Is.EqualTo("Usable in Stun"));

            var spec = new AbilityMetadataSpec(
                cooldownSeconds: 5f,
                alternateCooldownSeconds: 2f,
                activationCost: 30f,
                costPerSecond: 10f,
                castConditions: AbilityCastConditionFlags.Instant | AbilityCastConditionFlags.ActionCancel | AbilityCastConditionFlags.UsableWhileStunned,
                compactCastConditions: false);

            foreach (string locale in DescriptionLabelCatalog.SupportedBuiltInLocales)
            {
                var items = AbilityMetadataProjector.Project(spec, locale);
                Assert.That(items.Count, Is.EqualTo(7), $"Unexpected item count for {locale}");
                for (int i = 0; i < items.Count; i++)
                {
                    Assert.That(items[i].PlainText, Is.Not.Null.And.Not.Empty, $"Empty text for {locale} item {i}");
                    Assert.That(items[i].PlainText, Does.Not.Contain("DescAbilityCond_"), $"Unresolved key for {locale}");
                    Assert.That(items[i].PlainText, Does.Not.Contain("ClassAbility"), $"Unresolved key for {locale}");
                }
            }
        }
    }
}
