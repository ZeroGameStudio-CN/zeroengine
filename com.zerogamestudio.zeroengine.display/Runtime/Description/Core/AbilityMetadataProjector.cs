using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZeroEngine.Description
{
    [Flags]
    public enum AbilityCastConditionFlags
    {
        None = 0,
        Instant = 1 << 0,
        ActionCancel = 1 << 1,
        UsableWhileStunned = 1 << 2,
    }

    public enum AbilityMetricKind
    {
        Cooldown = 0,
        AlternateCooldown = 1,
        ActivationCost = 2,
        SustainedCost = 3,
        CastCondition = 4,
    }

    /// <summary>
    /// Engine-agnostic input describing an ability's cooldown, resource costs, and exceptional cast conditions.
    /// </summary>
    public readonly struct AbilityMetadataSpec
    {
        public float CooldownSeconds { get; }
        public float AlternateCooldownSeconds { get; }
        public string AlternateCooldownLabelKey { get; }
        public float ActivationCost { get; }
        public float CostPerSecond { get; }
        public string ResourceDisplayName { get; }
        public string ResourceIconAnchor { get; }
        public string ResourceIconSpace { get; }
        public AbilityCastConditionFlags CastConditions { get; }
        public bool CompactCastConditions { get; }

        public AbilityMetadataSpec(
            float cooldownSeconds = 0f,
            float alternateCooldownSeconds = 0f,
            float activationCost = 0f,
            float costPerSecond = 0f,
            AbilityCastConditionFlags castConditions = AbilityCastConditionFlags.None,
            string resourceDisplayName = null,
            string resourceIconAnchor = null,
            string resourceIconSpace = null,
            string alternateCooldownLabelKey = null,
            bool compactCastConditions = true)
        {
            CooldownSeconds = cooldownSeconds;
            AlternateCooldownSeconds = alternateCooldownSeconds;
            ActivationCost = activationCost;
            CostPerSecond = costPerSecond;
            CastConditions = castConditions;
            ResourceDisplayName = resourceDisplayName;
            ResourceIconAnchor = resourceIconAnchor;
            ResourceIconSpace = resourceIconSpace;
            AlternateCooldownLabelKey = string.IsNullOrWhiteSpace(alternateCooldownLabelKey)
                ? DescriptionLabelKeys.AbilityCooldownDuringAlternate
                : alternateCooldownLabelKey;
            CompactCastConditions = compactCastConditions;
        }
    }

    /// <summary>
    /// Single resolved ability metadata item (cooldown, cost, or exceptional cast condition) ready for
    /// either inline TMP markup formatting or structured <see cref="DescriptionChip"/> projection.
    /// </summary>
    public readonly struct AbilityMetricItem
    {
        public AbilityMetricKind Kind { get; }
        public string Key { get; }
        public string Prefix { get; }
        public string ValueText { get; }
        public string Suffix { get; }
        public string IconAnchor { get; }
        public string IconSpace { get; }
        public string SemanticRole { get; }
        public bool IsHighlightCondition { get; }
        public string PlainText { get; }

        public AbilityMetricItem(
            AbilityMetricKind kind,
            string key,
            string prefix,
            string valueText,
            string suffix,
            string semanticRole,
            string plainText,
            string iconAnchor = null,
            string iconSpace = null,
            bool isHighlightCondition = false)
        {
            Kind = kind;
            Key = key ?? string.Empty;
            Prefix = prefix ?? string.Empty;
            ValueText = valueText ?? string.Empty;
            Suffix = suffix ?? string.Empty;
            SemanticRole = semanticRole ?? "semantic.metric";
            PlainText = plainText ?? string.Empty;
            IconAnchor = iconAnchor;
            IconSpace = iconSpace;
            IsHighlightCondition = isHighlightCondition;
        }
    }

    public readonly struct AbilityMetricMarkupStyle
    {
        internal const string DefaultMetricHex = "#C8D0DC";
        internal const string DefaultValueHex = "#FFFFFF";
        internal const int DefaultSizePercent = 88;
        internal const string DefaultLeadingSpace = "  ";
        internal const string DefaultSeparator = "· ";

        public static AbilityMetricMarkupStyle Default => new AbilityMetricMarkupStyle(DefaultMetricHex, DefaultValueHex);

        public string MetricColorHex { get; }
        public string ValueColorHex { get; }
        public string ConditionColorHex { get; }
        public string HighlightConditionColorHex { get; }
        public string SeparatorColorHex { get; }
        public int SizePercent { get; }
        public string LeadingSpace { get; }
        public string FirstLeadingSpace { get; }
        public string Separator { get; }
        public bool BoldValues { get; }
        public bool BoldConditions { get; }

        public AbilityMetricMarkupStyle(
            string metricColorHex,
            string valueColorHex,
            string conditionColorHex = null,
            string highlightConditionColorHex = null,
            int sizePercent = DefaultSizePercent,
            string leadingSpace = DefaultLeadingSpace,
            string separator = DefaultSeparator,
            bool boldValues = true,
            bool boldConditions = false,
            string separatorColorHex = null,
            string firstLeadingSpace = null)
        {
            MetricColorHex = NormalizeHex(metricColorHex, DefaultMetricHex);
            ValueColorHex = NormalizeHex(valueColorHex, DefaultValueHex);
            ConditionColorHex = NormalizeHex(conditionColorHex, MetricColorHex);
            HighlightConditionColorHex = NormalizeHex(highlightConditionColorHex, ConditionColorHex);
            SeparatorColorHex = NormalizeHex(separatorColorHex, MetricColorHex);
            SizePercent = sizePercent > 0 ? sizePercent : DefaultSizePercent;
            LeadingSpace = leadingSpace ?? DefaultLeadingSpace;
            FirstLeadingSpace = firstLeadingSpace ?? LeadingSpace;
            Separator = separator ?? DefaultSeparator;
            BoldValues = boldValues;
            BoldConditions = boldConditions;
        }

        internal static string NormalizeHex(string raw, string fallback)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            string trimmed = raw.Trim();
            int start = trimmed[0] == '#' ? 1 : 0;
            int hexLen = trimmed.Length - start;
            if (hexLen != 3 && hexLen != 4 && hexLen != 6 && hexLen != 8)
                return fallback;
            for (int i = start; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!isHex) return fallback;
            }
            return start == 1 ? trimmed : "#" + trimmed;
        }
    }

    /// <summary>
    /// Converged, pure-C# projector for ability cooldowns, resource costs, and exceptional cast conditions.
    /// Produces structured items, <see cref="DescriptionChip"/> lists, and inline TMP heading markup
    /// backed by <see cref="DescriptionLabelCatalog"/> with host <see cref="ITemplateSource"/> override precedence.
    /// </summary>
    public static class AbilityMetadataProjector
    {
        public const string RoleMetric = "semantic.ability.metric";
        public const string RoleCost = "semantic.ability.cost";
        public const string RoleCondition = "semantic.ability.condition";
        public const string RoleConditionHighlight = "semantic.ability.condition.highlight";

        private const float FloatEqualityEpsilon = 0.0001f;
        private const string DefaultNumberFormat = "0.##";

        public static IReadOnlyList<AbilityMetricItem> Project(
            in AbilityMetadataSpec spec,
            string localeCode,
            ITemplateSource overrideSource = null,
            string overrideTableId = DescriptionLabelKeys.DefaultHostTableId,
            CultureInfo numberCulture = null)
        {
            var items = new List<AbilityMetricItem>(6);
            var culture = numberCulture ?? CultureInfo.InvariantCulture;
            bool hasPrimaryCooldown = IsPositiveFinite(spec.CooldownSeconds);

            if (hasPrimaryCooldown)
            {
                items.Add(BuildTemplateMetric(
                    AbilityMetricKind.Cooldown,
                    "cooldown",
                    DescriptionLabelKeys.AbilityCooldown,
                    spec.CooldownSeconds,
                    RoleMetric,
                    localeCode,
                    overrideSource,
                    overrideTableId,
                    culture));
            }

            if (IsPositiveFinite(spec.AlternateCooldownSeconds) &&
                (!hasPrimaryCooldown || Math.Abs(spec.CooldownSeconds - spec.AlternateCooldownSeconds) > FloatEqualityEpsilon))
            {
                items.Add(BuildTemplateMetric(
                    AbilityMetricKind.AlternateCooldown,
                    "cooldown.alternate",
                    spec.AlternateCooldownLabelKey,
                    spec.AlternateCooldownSeconds,
                    RoleMetric,
                    localeCode,
                    overrideSource,
                    overrideTableId,
                    culture));
            }

            if (IsPositiveFinite(spec.ActivationCost))
            {
                items.Add(BuildCostMetric(
                    AbilityMetricKind.ActivationCost,
                    "cost.activation",
                    DescriptionLabelKeys.AbilityActivationCost,
                    spec.ActivationCost,
                    spec.ResourceDisplayName,
                    spec.ResourceIconAnchor,
                    spec.ResourceIconSpace,
                    localeCode,
                    overrideSource,
                    overrideTableId,
                    culture));
            }

            if (IsPositiveFinite(spec.CostPerSecond))
            {
                items.Add(BuildCostMetric(
                    AbilityMetricKind.SustainedCost,
                    "cost.sustained",
                    DescriptionLabelKeys.AbilityCostPerSecond,
                    spec.CostPerSecond,
                    spec.ResourceDisplayName,
                    spec.ResourceIconAnchor,
                    spec.ResourceIconSpace,
                    localeCode,
                    overrideSource,
                    overrideTableId,
                    culture));
            }

            AppendCastConditionItems(items, spec.CastConditions, spec.CompactCastConditions, localeCode, overrideSource, overrideTableId);
            return items;
        }

        public static IReadOnlyList<DescriptionChip> ToChips(
            IReadOnlyList<AbilityMetricItem> items,
            string groupId = "ability-meta")
        {
            if (items == null || items.Count == 0)
                return Array.Empty<DescriptionChip>();

            string effectiveGroup = string.IsNullOrWhiteSpace(groupId) ? "ability-meta" : groupId;
            var chips = new List<DescriptionChip>(items.Count);
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (string.IsNullOrWhiteSpace(item.PlainText)) continue;
                var state = item.IsHighlightCondition ? ChipVisualState.Highlighted : ChipVisualState.Normal;
                chips.Add(new DescriptionChip(
                    effectiveGroup,
                    item.Key,
                    item.PlainText,
                    item.SemanticRole,
                    state,
                    priority: chips.Count,
                    iconId: IsValidTmpToken(item.IconAnchor) ? item.IconAnchor.Trim() : null));
            }
            return chips;
        }

        public static string FormatInlineTmpMetrics(
            IReadOnlyList<AbilityMetricItem> items,
            in AbilityMetricMarkupStyle style)
        {
            if (items == null || items.Count == 0)
                return string.Empty;

            bool isDefaultStruct = style.SizePercent <= 0 && style.MetricColorHex == null && style.ValueColorHex == null;
            string metricHex = AbilityMetricMarkupStyle.NormalizeHex(style.MetricColorHex, AbilityMetricMarkupStyle.DefaultMetricHex);
            string valueHex = AbilityMetricMarkupStyle.NormalizeHex(style.ValueColorHex, AbilityMetricMarkupStyle.DefaultValueHex);
            string conditionHex = AbilityMetricMarkupStyle.NormalizeHex(style.ConditionColorHex, metricHex);
            string highlightHex = AbilityMetricMarkupStyle.NormalizeHex(style.HighlightConditionColorHex, conditionHex);
            string sepHex = AbilityMetricMarkupStyle.NormalizeHex(style.SeparatorColorHex, metricHex);
            int sizePercent = style.SizePercent > 0 ? style.SizePercent : AbilityMetricMarkupStyle.DefaultSizePercent;
            string leadingSpace = style.LeadingSpace ?? AbilityMetricMarkupStyle.DefaultLeadingSpace;
            string firstLeadingSpace = style.FirstLeadingSpace ?? leadingSpace;
            string separator = style.Separator ?? AbilityMetricMarkupStyle.DefaultSeparator;
            bool boldValues = isDefaultStruct || style.BoldValues;
            bool boldConditions = style.BoldConditions;

            var sb = new StringBuilder(items.Count * 48);
            int emitted = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (IsEmptyItem(in item)) continue;

                sb.Append(emitted == 0 ? firstLeadingSpace : leadingSpace)
                  .Append("<size=").Append(sizePercent).Append("%><nobr>");
                if (emitted > 0 && !string.IsNullOrEmpty(separator))
                    sb.Append("<color=").Append(sepHex).Append('>').Append(separator).Append("</color>");

                if (item.Kind == AbilityMetricKind.CastCondition)
                {
                    string condHex = item.IsHighlightCondition ? highlightHex : conditionHex;
                    sb.Append("<color=").Append(condHex).Append('>');
                    if (boldConditions) sb.Append("<b>");
                    sb.Append(item.PlainText);
                    if (boldConditions) sb.Append("</b>");
                    sb.Append("</color>");
                }
                else
                {
                    sb.Append("<color=").Append(metricHex).Append('>');
                    if (IsValidTmpToken(item.IconAnchor))
                    {
                        sb.Append("<link=\"").Append(item.IconAnchor.Trim()).Append("\">")
                          .Append(item.Prefix)
                          .Append("</link>");
                        if (!string.IsNullOrEmpty(item.IconSpace))
                            sb.Append(item.IconSpace);
                        sb.Append(' ');
                    }
                    else if (!string.IsNullOrEmpty(item.Prefix))
                    {
                        sb.Append(item.Prefix);
                    }

                    if (!string.IsNullOrEmpty(item.ValueText))
                    {
                        sb.Append("<color=").Append(valueHex).Append('>');
                        if (boldValues) sb.Append("<b>");
                        sb.Append(item.ValueText);
                        if (boldValues) sb.Append("</b>");
                        sb.Append("</color>");
                    }

                    if (!string.IsNullOrEmpty(item.Suffix))
                        sb.Append(item.Suffix);

                    sb.Append("</color>");
                }

                sb.Append("</nobr></size>");
                emitted++;
            }
            return sb.ToString();
        }

        public static bool IsValidTmpToken(string token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            string trimmed = token.Trim();
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == '"' || c == '<' || c == '>' || char.IsWhiteSpace(c) || char.IsControl(c))
                    return false;
            }
            return true;
        }

        private const float MinDisplayablePositive = 0.005f;

        private static bool IsPositiveFinite(float value) =>
            !float.IsNaN(value) && !float.IsInfinity(value) && value >= MinDisplayablePositive;

        private static bool IsEmptyItem(in AbilityMetricItem item) =>
            string.IsNullOrEmpty(item.PlainText) &&
            string.IsNullOrEmpty(item.Prefix) &&
            string.IsNullOrEmpty(item.ValueText) &&
            string.IsNullOrEmpty(item.Suffix);

        private static AbilityMetricItem BuildTemplateMetric(
            AbilityMetricKind kind,
            string key,
            string labelKey,
            float amount,
            string semanticRole,
            string localeCode,
            ITemplateSource overrideSource,
            string overrideTableId,
            CultureInfo culture)
        {
            string template = DescriptionLabelCatalog.Resolve(labelKey, localeCode, overrideSource, overrideTableId);
            if (!TryLocateZeroPlaceholder(template, out int start, out int length, out string formatSpec))
            {
                string valueText = FormatNumber(amount, culture, null);
                string fallback = $"{template} {valueText}";
                return new AbilityMetricItem(kind, key, template + " ", valueText, string.Empty, semanticRole, fallback);
            }

            string formattedValue = FormatNumber(amount, culture, formatSpec);
            string prefix = template.Substring(0, start);
            string suffix = template.Substring(start + length);
            string plain = prefix + formattedValue + suffix;
            return new AbilityMetricItem(kind, key, prefix, formattedValue, suffix, semanticRole, plain);
        }

        private static bool TryLocateZeroPlaceholder(string template, out int start, out int length, out string formatSpec)
        {
            start = -1;
            length = 0;
            formatSpec = null;
            if (string.IsNullOrEmpty(template)) return false;

            int idx = template.IndexOf("{0", StringComparison.Ordinal);
            while (idx >= 0)
            {
                int next = idx + 2;
                if (next < template.Length && template[next] == '}')
                {
                    start = idx;
                    length = 3;
                    return true;
                }
                if (next < template.Length && template[next] == ':')
                {
                    int close = template.IndexOf('}', next + 1);
                    if (close > next)
                    {
                        start = idx;
                        length = close - idx + 1;
                        formatSpec = template.Substring(next + 1, close - next - 1);
                        return true;
                    }
                }
                idx = template.IndexOf("{0", idx + 2, StringComparison.Ordinal);
            }
            return false;
        }

        private static AbilityMetricItem BuildCostMetric(
            AbilityMetricKind kind,
            string key,
            string labelKey,
            float amount,
            string resourceDisplayName,
            string iconAnchor,
            string iconSpace,
            string localeCode,
            ITemplateSource overrideSource,
            string overrideTableId,
            CultureInfo culture)
        {
            string label = DescriptionLabelCatalog.Resolve(labelKey, localeCode, overrideSource, overrideTableId);
            string valueText = FormatNumber(amount, culture, null);
            bool hasIcon = IsValidTmpToken(iconAnchor);
            string cleanResource = string.IsNullOrWhiteSpace(resourceDisplayName) ? null : resourceDisplayName.Trim();
            string inlineSuffix = !hasIcon && cleanResource != null ? " " + cleanResource : string.Empty;
            string prefix = hasIcon ? label : label + " ";
            string plain = cleanResource != null ? $"{label} {valueText} {cleanResource}" : $"{label} {valueText}";

            return new AbilityMetricItem(
                kind,
                key,
                prefix,
                valueText,
                inlineSuffix,
                RoleCost,
                plain,
                iconAnchor: hasIcon ? iconAnchor.Trim() : null,
                iconSpace: hasIcon ? iconSpace : null);
        }

        private static void AppendCastConditionItems(
            List<AbilityMetricItem> items,
            AbilityCastConditionFlags conditions,
            bool compact,
            string localeCode,
            ITemplateSource overrideSource,
            string overrideTableId)
        {
            if (conditions == AbilityCastConditionFlags.None)
                return;

            bool instant = (conditions & AbilityCastConditionFlags.Instant) != 0;
            bool actionCancel = (conditions & AbilityCastConditionFlags.ActionCancel) != 0;
            bool usableWhileStunned = (conditions & AbilityCastConditionFlags.UsableWhileStunned) != 0;

            if (instant)
            {
                string label = DescriptionLabelCatalog.Resolve(
                    DescriptionLabelKeys.AbilityConditionInstant, localeCode, overrideSource, overrideTableId);
                items.Add(new AbilityMetricItem(
                    AbilityMetricKind.CastCondition,
                    "condition.instant",
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    RoleCondition,
                    label));
            }

            if (actionCancel && (!compact || (!instant && !usableWhileStunned)))
            {
                string label = DescriptionLabelCatalog.Resolve(
                    DescriptionLabelKeys.AbilityConditionActionCancel, localeCode, overrideSource, overrideTableId);
                items.Add(new AbilityMetricItem(
                    AbilityMetricKind.CastCondition,
                    "condition.action-cancel",
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    RoleCondition,
                    label));
            }

            if (usableWhileStunned)
            {
                string label = DescriptionLabelCatalog.Resolve(
                    DescriptionLabelKeys.AbilityConditionUsableWhileStunned, localeCode, overrideSource, overrideTableId);
                items.Add(new AbilityMetricItem(
                    AbilityMetricKind.CastCondition,
                    "condition.usable-while-stunned",
                    string.Empty,
                    string.Empty,
                    string.Empty,
                    RoleConditionHighlight,
                    label,
                    isHighlightCondition: true));
            }
        }

        private static string FormatNumber(float amount, CultureInfo culture, string formatSpec)
        {
            var effectiveCulture = culture ?? CultureInfo.InvariantCulture;
            if (!string.IsNullOrWhiteSpace(formatSpec))
            {
                try { return amount.ToString(formatSpec, effectiveCulture); }
                catch (FormatException) { /* Fall back to canonical compact decimal format. */ }
            }
            return amount.ToString(DefaultNumberFormat, effectiveCulture);
        }
    }
}
