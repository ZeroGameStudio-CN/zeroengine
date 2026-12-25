using System;
using System.Collections.Generic;
using System.Globalization;

namespace ZeroEngine.Description
{
    public enum DescriptionDiagnosticSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public readonly struct DescriptionDiagnostic
    {
        public DescriptionDiagnostic(
            DescriptionDiagnosticSeverity severity,
            string code,
            string message,
            string source = null,
            int offset = -1,
            int length = 0)
        {
            Severity = severity;
            Code = code ?? string.Empty;
            Message = message ?? string.Empty;
            Source = source ?? string.Empty;
            Offset = offset;
            Length = length;
        }

        public DescriptionDiagnosticSeverity Severity { get; }
        public string Code { get; }
        public string Message { get; }
        public string Source { get; }
        public int Offset { get; }
        public int Length { get; }

        public override string ToString() => $"[{Severity}:{Code}] {Message}";
    }

    public readonly struct DependencyKey : IEquatable<DependencyKey>
    {
        public DependencyKey(string domain, string id)
        {
            Domain = domain ?? string.Empty;
            Id = id ?? string.Empty;
        }

        public string Domain { get; }
        public string Id { get; }

        public bool Equals(DependencyKey other) =>
            StringComparer.OrdinalIgnoreCase.Equals(Domain, other.Domain) &&
            StringComparer.Ordinal.Equals(Id, other.Id);

        public override bool Equals(object obj) => obj is DependencyKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (StringComparer.OrdinalIgnoreCase.GetHashCode(Domain ?? string.Empty) * 397) ^
                       StringComparer.Ordinal.GetHashCode(Id ?? string.Empty);
            }
        }

        public override string ToString() => $"{Domain}:{Id}";
    }

    /// <summary>Immutable set of trackable dependencies used for version-counter invalidation.</summary>
    public sealed class DependencySet
    {
        public static readonly DependencySet Empty = new DependencySet(Array.Empty<DependencyKey>());

        private readonly DependencyKey[] _keys;
        private readonly HashSet<DependencyKey> _lookup;

        public DependencySet(IEnumerable<DependencyKey> keys)
        {
            var unique = new HashSet<DependencyKey>();
            var ordered = new List<DependencyKey>();
            if (keys != null)
            {
                foreach (var key in keys)
                {
                    if (string.IsNullOrEmpty(key.Domain)) continue;
                    if (unique.Add(key))
                        ordered.Add(key);
                }
            }

            _keys = ordered.Count == 0 ? Array.Empty<DependencyKey>() : ordered.ToArray();
            _lookup = unique;
        }

        public IReadOnlyList<DependencyKey> Keys => _keys;
        public int Count => _keys.Length;
        public bool Contains(DependencyKey key) => _lookup.Contains(key);
        public bool ContainsDomain(string domain)
        {
            if (string.IsNullOrEmpty(domain)) return false;
            for (int i = 0; i < _keys.Length; i++)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(_keys[i].Domain, domain))
                    return true;
            }
            return false;
        }

        public static DependencySet Union(params DependencySet[] sets)
        {
            var merged = new List<DependencyKey>();
            if (sets != null)
            {
                for (int i = 0; i < sets.Length; i++)
                {
                    if (sets[i] == null) continue;
                    var keys = sets[i].Keys;
                    for (int k = 0; k < keys.Count; k++)
                        merged.Add(keys[k]);
                }
            }

            return merged.Count == 0 ? Empty : new DependencySet(merged);
        }
    }

    /// <summary>Canonical reference to a game entity, glossary concept, tag, or status.</summary>
    public readonly struct SemanticRef : IEquatable<SemanticRef>
    {
        private static readonly IReadOnlyDictionary<string, string> EmptyOptions =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public SemanticRef(
            string @namespace,
            string id,
            string surfaceText = null,
            IReadOnlyDictionary<string, string> options = null)
        {
            Namespace = (@namespace ?? string.Empty).Trim();
            Id = (id ?? string.Empty).Trim();
            SurfaceText = string.IsNullOrEmpty(surfaceText) ? null : surfaceText;
            Options = options ?? EmptyOptions;
        }

        public string Namespace { get; }
        public string Id { get; }
        /// <summary>Optional translator-authored inflected surface form (e.g. Russian case/Korean phrasing).</summary>
        public string SurfaceText { get; }
        public IReadOnlyDictionary<string, string> Options { get; }
        public bool IsValid => !string.IsNullOrEmpty(Namespace) && !string.IsNullOrEmpty(Id);
        public string CanonicalKey => $"{Namespace}:{Id}";

        public bool Equals(SemanticRef other) =>
            StringComparer.OrdinalIgnoreCase.Equals(Namespace, other.Namespace) &&
            StringComparer.Ordinal.Equals(Id, other.Id);

        public override bool Equals(object obj) => obj is SemanticRef other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (StringComparer.OrdinalIgnoreCase.GetHashCode(Namespace ?? string.Empty) * 397) ^
                       StringComparer.Ordinal.GetHashCode(Id ?? string.Empty);
            }
        }

        public override string ToString() =>
            string.IsNullOrEmpty(SurfaceText) ? CanonicalKey : $"{CanonicalKey}|text={SurfaceText}";
    }

    /// <summary>Reference to a declarative value slot or positional/named parameter.</summary>
    public readonly struct ValueRef : IEquatable<ValueRef>
    {
        private static readonly IReadOnlyDictionary<string, string> EmptyOptions =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public ValueRef(
            string slotId,
            string format = null,
            bool isPositional = false,
            int positionalIndex = -1,
            IReadOnlyDictionary<string, string> options = null)
        {
            SlotId = (slotId ?? string.Empty).Trim();
            Format = string.IsNullOrEmpty(format) ? null : format.Trim();
            IsPositional = isPositional;
            PositionalIndex = positionalIndex;
            Options = options ?? EmptyOptions;
        }

        public string SlotId { get; }
        public string Format { get; }
        public bool IsPositional { get; }
        public int PositionalIndex { get; }
        public IReadOnlyDictionary<string, string> Options { get; }
        public bool IsValid => !string.IsNullOrEmpty(SlotId);

        public bool Equals(ValueRef other) =>
            StringComparer.OrdinalIgnoreCase.Equals(SlotId, other.SlotId) &&
            StringComparer.Ordinal.Equals(Format ?? string.Empty, other.Format ?? string.Empty);

        public override bool Equals(object obj) => obj is ValueRef other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                return (StringComparer.OrdinalIgnoreCase.GetHashCode(SlotId ?? string.Empty) * 397) ^
                       StringComparer.Ordinal.GetHashCode(Format ?? string.Empty);
            }
        }

        public override string ToString() =>
            string.IsNullOrEmpty(Format) ? SlotId : $"{SlotId}:{Format}";
    }

    public enum ResolvedValueType
    {
        None = 0,
        Float = 1,
        Int = 2,
        Percent = 3,
        Text = 4,
        Boolean = 5
    }

    /// <summary>Explicit four-state availability prevents missing/failed previews from silently rendering as real 0.</summary>
    public enum ValueAvailability
    {
        Known = 0,
        Missing = 1,
        Conditional = 2,
        Error = 3
    }

    public enum ValueTone
    {
        Neutral = 0,
        Positive = 1,
        Negative = 2,
        Modified = 3,
        Muted = 4
    }

    public readonly struct ResolvedValue
    {
        public ResolvedValue(
            ResolvedValueType valueType,
            ValueAvailability availability,
            double numericValue = 0d,
            string formattedText = null,
            string unit = null,
            string formulaText = null,
            double? baseValue = null,
            double? comparisonValue = null,
            ValueTone tone = ValueTone.Neutral,
            string diagnosticMessage = null,
            bool isUnboundContext = false)
        {
            ValueType = valueType;
            Availability = availability;
            NumericValue = numericValue;
            FormattedText = formattedText;
            Unit = unit ?? string.Empty;
            FormulaText = formulaText;
            BaseValue = baseValue;
            ComparisonValue = comparisonValue;
            Tone = tone;
            DiagnosticMessage = diagnosticMessage;
            IsUnboundContext = isUnboundContext;
        }

        public ResolvedValueType ValueType { get; }
        public ValueAvailability Availability { get; }
        public double NumericValue { get; }
        public string FormattedText { get; }
        public string Unit { get; }
        public string FormulaText { get; }
        public double? BaseValue { get; }
        public double? ComparisonValue { get; }
        public ValueTone Tone { get; }
        public string DiagnosticMessage { get; }
        public bool IsUnboundContext { get; }
        public bool IsKnown => Availability == ValueAvailability.Known;

        public string FormatDisplay(
            string formatOverride = null,
            CultureInfo culture = null,
            string numberDisplayMode = null,
            string missingFallback = null) =>
            FormatDisplay(formatOverride, culture, numberDisplayMode, missingFallback, out _);

        public string FormatDisplay(
            string formatOverride,
            CultureInfo culture,
            string numberDisplayMode,
            string missingFallback,
            out bool invalidFormat)
        {
            invalidFormat = false;
            if (Availability == ValueAvailability.Missing)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(missingFallback, MissingValueFallbackIds.Hide))
                    return string.Empty;
                if (StringComparer.OrdinalIgnoreCase.Equals(missingFallback, MissingValueFallbackIds.Dash))
                    return "—";
                return string.IsNullOrEmpty(FormulaText) ? (FormattedText ?? "—") : FormulaText;
            }
            if (Availability == ValueAvailability.Error)
                return string.IsNullOrEmpty(FormulaText) ? (FormattedText ?? "?") : FormulaText;

            var ci = culture ?? CultureInfo.InvariantCulture;
            string primary;
            if (!string.IsNullOrEmpty(FormattedText) && string.IsNullOrEmpty(formatOverride))
            {
                primary = FormattedText;
            }
            else
            {
                primary = FormatNumeric(NumericValue, formatOverride, ci, out invalidFormat);
            }

            if (Availability == ValueAvailability.Conditional)
                return string.IsNullOrEmpty(primary) ? (FormulaText ?? "—") : primary;

            if (StringComparer.OrdinalIgnoreCase.Equals(numberDisplayMode, NumberDisplayModeIds.BaseAndLive) &&
                BaseValue.HasValue &&
                Math.Abs(BaseValue.Value - NumericValue) > 0.0005d)
            {
                string baseStr = FormatNumeric(BaseValue.Value, formatOverride, ci, out bool baseInvalid);
                invalidFormat |= baseInvalid;
                return baseStr + " → " + primary;
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(numberDisplayMode, NumberDisplayModeIds.Delta) &&
                ComparisonValue.HasValue &&
                Math.Abs(ComparisonValue.Value - NumericValue) > 0.0005d)
            {
                double diff = NumericValue - ComparisonValue.Value;
                string sign = diff > 0d ? "+" : string.Empty;
                string diffStr = FormatNumeric(diff, formatOverride, ci, out bool diffInvalid);
                invalidFormat |= diffInvalid;
                return $"{primary} ({sign}{diffStr})";
            }

            if (StringComparer.OrdinalIgnoreCase.Equals(numberDisplayMode, NumberDisplayModeIds.Formula) &&
                !string.IsNullOrEmpty(FormulaText))
            {
                return $"{primary} [{FormulaText}]";
            }

            return primary;
        }

        private string FormatNumeric(double val, string formatOverride, CultureInfo ci, out bool invalidFormat)
        {
            invalidFormat = false;
            string number;
            switch (ValueType)
            {
                case ResolvedValueType.Text:
                    return FormattedText ?? string.Empty;
                case ResolvedValueType.Boolean:
                    return val != 0d ? "true" : "false";
                case ResolvedValueType.Int:
                {
                    long rounded = (long)Math.Round(val);
                    if (!string.IsNullOrEmpty(formatOverride))
                    {
                        try { number = rounded.ToString(formatOverride, ci); }
                        catch (FormatException)
                        {
                            invalidFormat = true;
                            number = rounded.ToString("0", ci);
                        }
                    }
                    else
                    {
                        number = rounded.ToString("0", ci);
                    }
                    break;
                }
                case ResolvedValueType.Percent:
                {
                    if (!string.IsNullOrEmpty(formatOverride))
                    {
                        if (TryFormatPercentWithSelfScalingFormat(val, formatOverride, ci, out string selfScaled, out bool badFmt))
                        {
                            invalidFormat = badFmt;
                            return selfScaled;
                        }
                        try { number = (val * 100d).ToString(formatOverride, ci) + "%"; }
                        catch (FormatException)
                        {
                            invalidFormat = true;
                            number = (val * 100d).ToString("0.#", ci) + "%";
                        }
                    }
                    else
                    {
                        number = (val * 100d).ToString("0.#", ci) + "%";
                    }
                    return number;
                }
                default:
                {
                    if (!string.IsNullOrEmpty(formatOverride))
                    {
                        try { number = val.ToString(formatOverride, ci); }
                        catch (FormatException)
                        {
                            invalidFormat = true;
                            number = val.ToString("0.##", ci);
                        }
                    }
                    else
                    {
                        number = val.ToString("0.##", ci);
                    }
                    break;
                }
            }

            if (string.IsNullOrEmpty(Unit))
                return number;
            return number + Unit;
        }

        private static bool TryFormatPercentWithSelfScalingFormat(
            double val,
            string formatOverride,
            CultureInfo ci,
            out string formatted,
            out bool invalidFormat)
        {
            formatted = null;
            invalidFormat = false;
            string trimmed = formatOverride.Trim();
            if (trimmed.Length == 0) return false;

            // Standard .NET percent specifier: P, p, P0, P1, P2...
            if (trimmed[0] == 'P' || trimmed[0] == 'p')
            {
                bool allDigits = true;
                for (int i = 1; i < trimmed.Length; i++)
                {
                    if (trimmed[i] < '0' || trimmed[i] > '9') { allDigits = false; break; }
                }

                if (allDigits)
                {
                    int precision = 2;
                    if (trimmed.Length > 1 && !int.TryParse(trimmed.Substring(1), NumberStyles.None, CultureInfo.InvariantCulture, out precision))
                    {
                        invalidFormat = true;
                        formatted = (val * 100d).ToString("0.#", ci) + "%";
                        return true;
                    }
                    if (ci == null || ci.Equals(CultureInfo.InvariantCulture))
                    {
                        string fixedFmt = precision <= 0 ? "0" : "0." + new string('0', Math.Min(precision, 15));
                        formatted = (val * 100d).ToString(fixedFmt, CultureInfo.InvariantCulture) + "%";
                        return true;
                    }
                    try
                    {
                        formatted = val.ToString(trimmed, ci);
                        return true;
                    }
                    catch (FormatException)
                    {
                        invalidFormat = true;
                        formatted = (val * 100d).ToString("0.#", ci) + "%";
                        return true;
                    }
                }
            }

            // Custom numeric format: inspect ONLY the active ';' format section for val
            // (so mixed formats like "0\\%;(0%)" scale positive and negative sections independently).
            string activeSection = SelectActiveNumericFormatSection(trimmed, val);
            InspectPercentFormat(activeSection, out bool hasUnescapedPercent, out bool hasLiteralPercent);
            if (hasUnescapedPercent || hasLiteralPercent)
            {
                try
                {
                    double targetValue = hasUnescapedPercent ? val : val * 100d;
                    formatted = targetValue.ToString(trimmed, ci);
                    return true;
                }
                catch (FormatException)
                {
                    invalidFormat = true;
                    formatted = (val * 100d).ToString("0.#", ci) + "%";
                    return true;
                }
            }

            return false;
        }

        private static string SelectActiveNumericFormatSection(string format, double val)
        {
            var sections = new List<string>(3);
            int start = 0;
            bool inSingleQuote = false;
            bool inDoubleQuote = false;
            for (int i = 0; i < format.Length; i++)
            {
                char c = format[i];
                if (c == '\\' && !inSingleQuote && !inDoubleQuote)
                {
                    i++;
                    continue;
                }
                if (c == '\'' && !inDoubleQuote) { inSingleQuote = !inSingleQuote; continue; }
                if (c == '"' && !inSingleQuote) { inDoubleQuote = !inDoubleQuote; continue; }
                if (c == ';' && !inSingleQuote && !inDoubleQuote)
                {
                    sections.Add(format.Substring(start, i - start));
                    start = i + 1;
                }
            }
            sections.Add(format.Substring(start));

            if (sections.Count <= 1) return sections[0];
            if (sections.Count == 2) return val < 0d ? sections[1] : sections[0];
            if (val > 0d) return sections[0];
            if (val < 0d) return sections[1];
            return sections[2];
        }

        private static void InspectPercentFormat(string format, out bool hasUnescapedPercent, out bool hasLiteralPercent)
        {
            hasUnescapedPercent = false;
            hasLiteralPercent = false;
            bool inSingleQuote = false;
            bool inDoubleQuote = false;
            for (int i = 0; i < format.Length; i++)
            {
                char c = format[i];
                if (c == '\\' && !inSingleQuote && !inDoubleQuote)
                {
                    if (i + 1 < format.Length && format[i + 1] == '%')
                        hasLiteralPercent = true;
                    i++;
                    continue;
                }
                if (c == '\'' && !inDoubleQuote) { inSingleQuote = !inSingleQuote; continue; }
                if (c == '"' && !inSingleQuote) { inDoubleQuote = !inDoubleQuote; continue; }
                if (c == '%')
                {
                    if (inSingleQuote || inDoubleQuote) hasLiteralPercent = true;
                    else hasUnescapedPercent = true;
                }
            }
        }

        public static ResolvedValue KnownNumber(
            double value,
            ResolvedValueType type = ResolvedValueType.Float,
            string unit = null,
            string formattedText = null,
            string formulaText = null,
            double? baseValue = null,
            double? comparisonValue = null,
            ValueTone tone = ValueTone.Neutral) =>
            new ResolvedValue(type, ValueAvailability.Known, value, formattedText, unit, formulaText, baseValue, comparisonValue, tone);

        public static ResolvedValue KnownText(string text, ValueTone tone = ValueTone.Neutral) =>
            new ResolvedValue(ResolvedValueType.Text, ValueAvailability.Known, 0d, text ?? string.Empty, null, null, null, null, tone);

        public static ResolvedValue Missing(string formulaFallback = null, string diagnostic = null) =>
            new ResolvedValue(ResolvedValueType.None, ValueAvailability.Missing, 0d, null, null, formulaFallback, null, null, ValueTone.Muted, diagnostic);

        /// <summary>
        /// Represents a registered slot whose domain binding object is absent from the resolve context
        /// (e.g. a generic caller parsing a Buff placeholder without binding a BuffData). In LegacyCompatible
        /// mode, the engine preserves the original RawToken verbatim instead of formatting a dash.
        /// </summary>
        public static ResolvedValue UnboundSlot(string diagnostic = null) =>
            new ResolvedValue(ResolvedValueType.None, ValueAvailability.Missing, 0d, null, null, null, null, null, ValueTone.Muted, diagnostic, isUnboundContext: true);

        public static ResolvedValue Conditional(string displayText, string formulaText = null, double numericValue = 0d) =>
            new ResolvedValue(ResolvedValueType.Float, ValueAvailability.Conditional, numericValue, displayText, null, formulaText, null, null, ValueTone.Modified);

        public static ResolvedValue Error(string diagnostic, string fallbackText = null) =>
            new ResolvedValue(ResolvedValueType.None, ValueAvailability.Error, 0d, fallbackText ?? "?", null, null, null, null, ValueTone.Negative, diagnostic);
    }

    public enum MessageSegmentKind
    {
        Literal = 0,
        SemanticRef = 1,
        ValueRef = 2,
        GrammarDirective = 3,
        Plural = 4,
        InputHint = 5
    }

    public readonly struct MessageSegment
    {
        public MessageSegment(string literal, int offset, int length)
        {
            Kind = MessageSegmentKind.Literal;
            Literal = literal ?? string.Empty;
            RawToken = Literal;
            SemanticRef = default;
            ValueRef = default;
            GrammarDirective = default;
            Plural = null;
            InputHint = default;
            Offset = offset;
            Length = length;
        }

        public MessageSegment(SemanticRef semanticRef, int offset, int length, string rawToken = null)
        {
            Kind = MessageSegmentKind.SemanticRef;
            Literal = null;
            RawToken = rawToken;
            SemanticRef = semanticRef;
            ValueRef = default;
            GrammarDirective = default;
            Plural = null;
            InputHint = default;
            Offset = offset;
            Length = length;
        }

        public MessageSegment(ValueRef valueRef, int offset, int length, string rawToken = null)
        {
            Kind = MessageSegmentKind.ValueRef;
            Literal = null;
            RawToken = rawToken;
            SemanticRef = default;
            ValueRef = valueRef;
            GrammarDirective = default;
            Plural = null;
            InputHint = default;
            Offset = offset;
            Length = length;
        }

        public MessageSegment(DescriptionGrammarDirective grammarDirective, int offset, int length, string rawToken = null)
        {
            Kind = MessageSegmentKind.GrammarDirective;
            Literal = null;
            RawToken = rawToken;
            SemanticRef = default;
            ValueRef = default;
            GrammarDirective = grammarDirective;
            Plural = null;
            InputHint = default;
            Offset = offset;
            Length = length;
        }

        public MessageSegment(DescriptionPluralSpec plural, int offset, int length, string rawToken = null)
        {
            Kind = MessageSegmentKind.Plural;
            Literal = null;
            RawToken = rawToken;
            SemanticRef = default;
            ValueRef = default;
            GrammarDirective = default;
            Plural = plural;
            InputHint = default;
            Offset = offset;
            Length = length;
        }

        public MessageSegment(DescriptionInputHintRef inputHint, int offset, int length, string rawToken = null)
        {
            Kind = MessageSegmentKind.InputHint;
            Literal = null;
            RawToken = rawToken;
            SemanticRef = default;
            ValueRef = default;
            GrammarDirective = default;
            Plural = null;
            InputHint = inputHint;
            Offset = offset;
            Length = length;
        }

        public MessageSegmentKind Kind { get; }
        public string Literal { get; }
        public string RawToken { get; }
        public SemanticRef SemanticRef { get; }
        public ValueRef ValueRef { get; }
        public DescriptionGrammarDirective GrammarDirective { get; }
        public DescriptionPluralSpec Plural { get; }
        public DescriptionInputHintRef InputHint { get; }
        public int Offset { get; }
        public int Length { get; }
    }

    /// <summary>Immutable, cacheable compiled representation of a localized template.</summary>
    public sealed class MessagePlan
    {
        public static readonly MessagePlan Empty = new MessagePlan(
            string.Empty,
            Array.Empty<MessageSegment>(),
            Array.Empty<SemanticRef>(),
            Array.Empty<ValueRef>(),
            Array.Empty<DescriptionDiagnostic>(),
            preserveUnresolvedTokens: false,
            inputHints: Array.Empty<DescriptionInputHintRef>());

        public MessagePlan(
            string sourceTemplate,
            IReadOnlyList<MessageSegment> segments,
            IReadOnlyList<SemanticRef> semanticRefs,
            IReadOnlyList<ValueRef> valueRefs,
            IReadOnlyList<DescriptionDiagnostic> diagnostics,
            bool preserveUnresolvedTokens = false,
            IReadOnlyList<DescriptionInputHintRef> inputHints = null)
        {
            SourceTemplate = sourceTemplate ?? string.Empty;
            Segments = segments ?? Array.Empty<MessageSegment>();
            SemanticRefs = semanticRefs ?? Array.Empty<SemanticRef>();
            ValueRefs = valueRefs ?? Array.Empty<ValueRef>();
            Diagnostics = diagnostics ?? Array.Empty<DescriptionDiagnostic>();
            PreserveUnresolvedTokens = preserveUnresolvedTokens;
            InputHints = inputHints ?? Array.Empty<DescriptionInputHintRef>();
        }

        public string SourceTemplate { get; }
        public IReadOnlyList<MessageSegment> Segments { get; }
        public IReadOnlyList<SemanticRef> SemanticRefs { get; }
        public IReadOnlyList<ValueRef> ValueRefs { get; }
        public IReadOnlyList<DescriptionInputHintRef> InputHints { get; }
        public IReadOnlyList<DescriptionDiagnostic> Diagnostics { get; }
        public bool PreserveUnresolvedTokens { get; }
        public bool HasErrors
        {
            get
            {
                for (int i = 0; i < Diagnostics.Count; i++)
                    if (Diagnostics[i].Severity == DescriptionDiagnosticSeverity.Error)
                        return true;
                return false;
            }
        }
    }

    public enum InlineSpanKind
    {
        Plain = 0,
        SemanticRef = 1,
        Value = 2,
        Emphasis = 3
    }

    public readonly struct InlineSpan
    {
        public InlineSpan(
            InlineSpanKind kind,
            string text,
            string semanticRole = null,
            SemanticRef? semanticRef = null,
            ResolvedValue? value = null,
            bool wrapInBrackets = false,
            string iconId = null)
        {
            Kind = kind;
            Text = text ?? string.Empty;
            SemanticRole = semanticRole ?? string.Empty;
            SemanticRef = semanticRef;
            Value = value;
            WrapInBrackets = wrapInBrackets;
            IconId = iconId ?? string.Empty;
        }

        public InlineSpanKind Kind { get; }
        public string Text { get; }
        public string SemanticRole { get; }
        public SemanticRef? SemanticRef { get; }
        public ResolvedValue? Value { get; }
        public bool WrapInBrackets { get; }
        public string IconId { get; }
    }

    public enum ChipVisualState
    {
        Normal = 0,
        Highlighted = 1,
        Muted = 2,
        Warning = 3
    }

    /// <summary>Structured metadata chip (e.g. Scaling, DamageType, Synergy, BuildTag, Risk).</summary>
    public readonly struct DescriptionChip
    {
        public DescriptionChip(
            string groupId,
            string id,
            string label,
            string semanticRole,
            ChipVisualState state = ChipVisualState.Normal,
            string iconId = null,
            int priority = 0,
            SemanticRef? reference = null)
        {
            GroupId = groupId ?? string.Empty;
            Id = id ?? string.Empty;
            Label = label ?? string.Empty;
            SemanticRole = semanticRole ?? string.Empty;
            State = state;
            IconId = iconId ?? string.Empty;
            Priority = priority;
            Reference = reference;
        }

        public string GroupId { get; }
        public string Id { get; }
        public string Label { get; }
        public string SemanticRole { get; }
        public ChipVisualState State { get; }
        public string IconId { get; }
        public int Priority { get; }
        public SemanticRef? Reference { get; }
    }

    public readonly struct DescriptionHeader
    {
        public DescriptionHeader(
            string title,
            string titleRole = null,
            string badgeText = null,
            string badgeRole = null,
            string subtitle = null,
            string subtitleRole = null)
        {
            Title = title ?? string.Empty;
            TitleRole = titleRole ?? string.Empty;
            BadgeText = badgeText ?? string.Empty;
            BadgeRole = badgeRole ?? string.Empty;
            Subtitle = subtitle ?? string.Empty;
            SubtitleRole = subtitleRole ?? string.Empty;
        }

        public string Title { get; }
        public string TitleRole { get; }
        public string BadgeText { get; }
        public string BadgeRole { get; }
        public string Subtitle { get; }
        public string SubtitleRole { get; }
    }

    public enum SectionVisibility
    {
        Folded = 0,
        Expanded = 1,
        Both = 2
    }

    public readonly struct DescriptionRow
    {
        public DescriptionRow(
            string label,
            string valueText,
            string labelRole = null,
            string valueRole = null,
            string secondaryText = null,
            IReadOnlyList<InlineSpan> spans = null)
        {
            Label = label ?? string.Empty;
            ValueText = valueText ?? string.Empty;
            LabelRole = labelRole ?? string.Empty;
            ValueRole = valueRole ?? string.Empty;
            SecondaryText = secondaryText ?? string.Empty;
            Spans = spans ?? Array.Empty<InlineSpan>();
        }

        public string Label { get; }
        public string ValueText { get; }
        public string LabelRole { get; }
        public string ValueRole { get; }
        public string SecondaryText { get; }
        public IReadOnlyList<InlineSpan> Spans { get; }
    }

    public sealed class DescriptionSection
    {
        public DescriptionSection(
            string sectionId,
            SectionVisibility visibility,
            string title = null,
            string titleRole = null,
            IReadOnlyList<InlineSpan> spans = null,
            IReadOnlyList<DescriptionRow> rows = null,
            int priority = 0,
            string categoryId = null)
        {
            SectionId = sectionId ?? string.Empty;
            CategoryId = string.IsNullOrEmpty(categoryId) ? SectionId : categoryId;
            Visibility = visibility;
            Title = title ?? string.Empty;
            TitleRole = titleRole ?? string.Empty;
            Spans = spans ?? Array.Empty<InlineSpan>();
            Rows = rows ?? Array.Empty<DescriptionRow>();
            Priority = priority;
        }

        public string SectionId { get; }
        public string CategoryId { get; }
        public SectionVisibility Visibility { get; }
        public string Title { get; }
        public string TitleRole { get; }
        public IReadOnlyList<InlineSpan> Spans { get; }
        public IReadOnlyList<DescriptionRow> Rows { get; }
        public int Priority { get; }
        public bool HasContent => Spans.Count > 0 || Rows.Count > 0;
    }

    public sealed class GlossaryEntry
    {
        public GlossaryEntry(
            SemanticRef reference,
            string displayName,
            string semanticRole,
            IReadOnlyList<InlineSpan> definitionSpans,
            string plainDefinition = null,
            string badgeText = null,
            GlossarySalience salience = GlossarySalience.Standard,
            int depth = 1)
        {
            Reference = reference;
            DisplayName = displayName ?? string.Empty;
            SemanticRole = semanticRole ?? string.Empty;
            DefinitionSpans = definitionSpans ?? Array.Empty<InlineSpan>();
            PlainDefinition = plainDefinition ?? string.Empty;
            BadgeText = badgeText ?? string.Empty;
            Salience = salience;
            Depth = Math.Max(1, depth);
        }

        public SemanticRef Reference { get; }
        public string DisplayName { get; }
        public string SemanticRole { get; }
        public IReadOnlyList<InlineSpan> DefinitionSpans { get; }
        public string PlainDefinition { get; }
        public string BadgeText { get; }
        public GlossarySalience Salience { get; }
        public int Depth { get; }
    }

    public sealed class ResolvedMessage
    {
        public static readonly ResolvedMessage Empty = new ResolvedMessage(
            Array.Empty<InlineSpan>(),
            Array.Empty<GlossaryEntry>(),
            DependencySet.Empty,
            Array.Empty<DescriptionDiagnostic>(),
            hasExpandableReferences: false);

        public ResolvedMessage(
            IReadOnlyList<InlineSpan> spans,
            IReadOnlyList<GlossaryEntry> glossary,
            DependencySet dependencies,
            IReadOnlyList<DescriptionDiagnostic> diagnostics,
            bool hasExpandableReferences = false)
        {
            Spans = spans ?? Array.Empty<InlineSpan>();
            Glossary = glossary ?? Array.Empty<GlossaryEntry>();
            Dependencies = dependencies ?? DependencySet.Empty;
            Diagnostics = diagnostics ?? Array.Empty<DescriptionDiagnostic>();
            HasExpandableReferences = hasExpandableReferences || Glossary.Count > 0;
        }

        public IReadOnlyList<InlineSpan> Spans { get; }
        public IReadOnlyList<GlossaryEntry> Glossary { get; }
        public DependencySet Dependencies { get; }
        public IReadOnlyList<DescriptionDiagnostic> Diagnostics { get; }
        public bool HasExpandableReferences { get; }
    }

    /// <summary>Immutable, presentation-ready document consumed by UI without touching gameplay objects.</summary>
    public sealed class DescriptionDocument
    {
        public static readonly DescriptionDocument Empty = new DescriptionDocument(
            new DescriptionHeader(string.Empty),
            Array.Empty<DescriptionChip>(),
            Array.Empty<InlineSpan>(),
            Array.Empty<DescriptionSection>(),
            Array.Empty<GlossaryEntry>(),
            DependencySet.Empty,
            Array.Empty<DescriptionDiagnostic>(),
            canExpand: false);

        private readonly bool? _canExpand;

        public DescriptionDocument(
            DescriptionHeader header,
            IReadOnlyList<DescriptionChip> chips,
            IReadOnlyList<InlineSpan> summary,
            IReadOnlyList<DescriptionSection> sections,
            IReadOnlyList<GlossaryEntry> glossary,
            DependencySet dependencies,
            IReadOnlyList<DescriptionDiagnostic> diagnostics,
            bool? canExpand = null)
        {
            Header = header;
            Chips = chips ?? Array.Empty<DescriptionChip>();
            Summary = summary ?? Array.Empty<InlineSpan>();
            Sections = sections ?? Array.Empty<DescriptionSection>();
            Glossary = glossary ?? Array.Empty<GlossaryEntry>();
            Dependencies = dependencies ?? DependencySet.Empty;
            Diagnostics = diagnostics ?? Array.Empty<DescriptionDiagnostic>();
            _canExpand = canExpand;
        }

        public DescriptionHeader Header { get; }
        public IReadOnlyList<DescriptionChip> Chips { get; }
        public IReadOnlyList<InlineSpan> Summary { get; }
        public IReadOnlyList<DescriptionSection> Sections { get; }
        public IReadOnlyList<GlossaryEntry> Glossary { get; }
        public DependencySet Dependencies { get; }
        public IReadOnlyList<DescriptionDiagnostic> Diagnostics { get; }
        /// <summary>True when a richer disclosure tier (Detail/Inspector) has content even if folded mode lazily skipped building it.</summary>
        public bool CanExpand => _canExpand ?? HasDetails;

        public bool HasDetails
        {
            get
            {
                if (Glossary.Count > 0) return true;
                for (int i = 0; i < Sections.Count; i++)
                {
                    if (Sections[i].Visibility == SectionVisibility.Expanded && Sections[i].HasContent)
                        return true;
                }
                return false;
            }
        }
    }

    public sealed class SemanticReferenceResolution
    {
        public SemanticReferenceResolution(
            SemanticRef canonicalRef,
            string displayName,
            string semanticRole,
            string definitionTemplate = null,
            bool expandInGlossary = true,
            bool expandNestedRefs = true,
            bool wrapInBrackets = true,
            string badgeText = null,
            IReadOnlyList<DependencyKey> dependencies = null,
            GlossarySalience salience = GlossarySalience.Standard,
            Func<IDescriptionResolveContext, IDescriptionResolveContext> childContextFactory = null)
        {
            CanonicalRef = canonicalRef;
            DisplayName = displayName ?? string.Empty;
            SemanticRole = semanticRole ?? string.Empty;
            DefinitionTemplate = definitionTemplate;
            ExpandInGlossary = expandInGlossary;
            ExpandNestedRefs = expandNestedRefs;
            WrapInBrackets = wrapInBrackets;
            BadgeText = badgeText ?? string.Empty;
            Dependencies = dependencies ?? Array.Empty<DependencyKey>();
            Salience = salience;
            ChildContextFactory = childContextFactory;
        }

        public SemanticRef CanonicalRef { get; }
        public string DisplayName { get; }
        public string SemanticRole { get; }
        public string DefinitionTemplate { get; }
        public bool ExpandInGlossary { get; }
        public bool ExpandNestedRefs { get; }
        public bool WrapInBrackets { get; }
        public string BadgeText { get; }
        public IReadOnlyList<DependencyKey> Dependencies { get; }
        public GlossarySalience Salience { get; }
        /// <summary>Optional child scope factory invoked when expanding nested glossary definitions so parent dynamic values never leak into child entries.</summary>
        public Func<IDescriptionResolveContext, IDescriptionResolveContext> ChildContextFactory { get; }
    }

    public sealed class ValueSlotDescriptor
    {
        public ValueSlotDescriptor(
            string slotId,
            ResolvedValueType valueType,
            Func<IDescriptionResolveContext, ValueRef, ResolvedValue> reader,
            string unit = null,
            int precision = 2,
            IReadOnlyList<DependencyKey> dependencies = null,
            bool allowInExternalMods = false)
        {
            SlotId = slotId ?? throw new ArgumentNullException(nameof(slotId));
            ValueType = valueType;
            Reader = reader ?? throw new ArgumentNullException(nameof(reader));
            Unit = unit ?? string.Empty;
            Precision = precision;
            Dependencies = dependencies ?? Array.Empty<DependencyKey>();
            AllowInExternalMods = allowInExternalMods;
        }

        public string SlotId { get; }
        public ResolvedValueType ValueType { get; }
        public string Unit { get; }
        public int Precision { get; }
        public IReadOnlyList<DependencyKey> Dependencies { get; }
        public bool AllowInExternalMods { get; }
        public Func<IDescriptionResolveContext, ValueRef, ResolvedValue> Reader { get; }
    }

    public enum ProjectionMode
    {
        Definition = 0,
        Preview = 1,
        Comparison = 2,
        ActiveInstance = 3
    }

    public interface ITemplateSource
    {
        bool TryGetTemplate(string tableId, string entryKey, string localeCode, out string template);
    }

    public interface IDescriptionResolveContext
    {
        string LocaleCode { get; }
        ProjectionMode Mode { get; }
        CultureInfo Culture { get; }
        string ContextPrefix { get; }
        bool IsExternalModContent { get; }
        IReadOnlyList<object> PositionalArguments { get; }
        bool TryGetScopedValue(string slotId, out ResolvedValue value);
        bool TryGetContextObject<T>(string key, out T value);
    }

    public interface ISemanticNamespaceHandler
    {
        string Namespace { get; }
        bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution);
    }

    public interface ISemanticReferenceResolver
    {
        bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution);
    }

    public interface IValueSlotProvider
    {
        bool TryGetDescriptor(string slotId, out ValueSlotDescriptor descriptor);
    }

    public interface ILegacySyntaxAdapter
    {
        /// <summary>Attempt to parse a legacy token at offset; returns false if unmatched.</summary>
        bool TryMatch(string template, int offset, out int consumedLength, out MessageSegment segment);
    }

    public interface IDescriptionProjector<in TSubject>
    {
        DescriptionDocument Project(TSubject subject, IDescriptionResolveContext context);
    }

    /// <summary>Schema / security policy controlling allowed namespaces, slots, and limits during compilation.</summary>
    public sealed class MessageSchema
    {
        public static readonly MessageSchema Default = new MessageSchema();

        /// <summary>
        /// Compatibility schema for general host text surfaces: preserves unrecognized legacy tags,
        /// unbound `{...}` placeholders, literal `{{`/`}}`, and `&lt;noparse&gt;...&lt;/noparse&gt;` verbatim.
        /// </summary>
        public static readonly MessageSchema LegacyCompatible = new MessageSchema
        {
            AllowLegacySyntax = true,
            RespectNoParseTags = true,
            PreserveUnresolvedTokens = true
        };

        public string SourceId { get; set; } = string.Empty;
        public bool RestrictNamespaces { get; set; }
        public ISet<string> AllowedNamespaces { get; set; }
        public bool RestrictValueSlots { get; set; }
        public ISet<string> AllowedValueSlots { get; set; }
        public bool AllowLegacySyntax { get; set; } = true;
        public bool EnforceSafeSurfaceText { get; set; } = true;
        public bool RespectNoParseTags { get; set; } = true;
        public bool PreserveUnresolvedTokens { get; set; }
        public int MaxTemplateLength { get; set; } = 32 * 1024;
    }

    /// <summary>Host-configured registry holding namespaces, legacy syntax adapters, and declarative value slots.</summary>
    public sealed class DescriptionRegistry : ISemanticReferenceResolver, IValueSlotProvider
    {
        private readonly Dictionary<string, ISemanticNamespaceHandler> _handlers =
            new Dictionary<string, ISemanticNamespaceHandler>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SemanticRef> _aliases =
            new Dictionary<string, SemanticRef>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ValueSlotDescriptor> _valueSlots =
            new Dictionary<string, ValueSlotDescriptor>(StringComparer.OrdinalIgnoreCase);
        private readonly List<ILegacySyntaxAdapter> _legacyAdapters = new List<ILegacySyntaxAdapter>();

        public IReadOnlyList<ILegacySyntaxAdapter> LegacyAdapters => _legacyAdapters;
        public IInputHintResolver InputHintResolver { get; set; }

        public void RegisterNamespace(ISemanticNamespaceHandler handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (string.IsNullOrWhiteSpace(handler.Namespace))
                throw new ArgumentException("Namespace handler requires a non-empty namespace.", nameof(handler));
            _handlers[handler.Namespace.Trim()] = handler;
        }

        public void RegisterAlias(string aliasNamespace, string aliasId, SemanticRef canonicalTarget)
        {
            if (string.IsNullOrWhiteSpace(aliasNamespace) || string.IsNullOrWhiteSpace(aliasId))
                throw new ArgumentException("Alias namespace and id are required.");
            _aliases[$"{aliasNamespace.Trim()}:{aliasId.Trim()}"] = canonicalTarget;
        }

        public void RegisterLegacyAdapter(ILegacySyntaxAdapter adapter)
        {
            if (adapter == null) throw new ArgumentNullException(nameof(adapter));
            _legacyAdapters.Add(adapter);
        }

        public void RegisterValueSlot(ValueSlotDescriptor descriptor)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            _valueSlots[descriptor.SlotId.Trim()] = descriptor;
        }

        public bool HasNamespace(string @namespace) =>
            !string.IsNullOrWhiteSpace(@namespace) && _handlers.ContainsKey(@namespace.Trim());

        public SemanticRef Canonicalize(SemanticRef reference)
        {
            if (!reference.IsValid) return reference;
            if (_aliases.TryGetValue(reference.CanonicalKey, out var target))
            {
                return new SemanticRef(target.Namespace, target.Id, reference.SurfaceText ?? target.SurfaceText, reference.Options);
            }
            return reference;
        }

        public bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution)
        {
            var canonical = Canonicalize(reference);
            if (_handlers.TryGetValue(canonical.Namespace, out var handler))
                return handler.TryResolve(canonical, context, out resolution);

            resolution = null;
            return false;
        }

        public bool TryGetDescriptor(string slotId, out ValueSlotDescriptor descriptor)
        {
            if (string.IsNullOrWhiteSpace(slotId))
            {
                descriptor = null;
                return false;
            }
            return _valueSlots.TryGetValue(slotId.Trim(), out descriptor);
        }
    }

    public sealed class DescriptionResolveContext : IDescriptionResolveContext
    {
        private readonly Dictionary<string, ResolvedValue> _scopedValues =
            new Dictionary<string, ResolvedValue>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, object> _objects =
            new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);

        public string LocaleCode { get; set; } = "zh-CN";
        public ProjectionMode Mode { get; set; } = ProjectionMode.Definition;
        public CultureInfo Culture { get; set; } = CultureInfo.InvariantCulture;
        public string ContextPrefix { get; set; } = string.Empty;
        public bool IsExternalModContent { get; set; }
        public IReadOnlyList<object> PositionalArguments { get; set; } = Array.Empty<object>();

        public DescriptionResolveContext SetValue(string slotId, ResolvedValue value)
        {
            if (!string.IsNullOrWhiteSpace(slotId))
                _scopedValues[slotId.Trim()] = value;
            return this;
        }

        public DescriptionResolveContext SetObject(string key, object value)
        {
            if (!string.IsNullOrWhiteSpace(key))
                _objects[key.Trim()] = value;
            return this;
        }

        public bool TryGetScopedValue(string slotId, out ResolvedValue value)
        {
            if (string.IsNullOrWhiteSpace(slotId))
            {
                value = default;
                return false;
            }
            return _scopedValues.TryGetValue(slotId.Trim(), out value);
        }

        public bool TryGetContextObject<T>(string key, out T value)
        {
            if (!string.IsNullOrWhiteSpace(key) && _objects.TryGetValue(key.Trim(), out var raw) && raw is T typed)
            {
                value = typed;
                return true;
            }
            value = default;
            return false;
        }

        public DescriptionResolveContext CreateChildScope(
            bool inheritScopedValues = false,
            bool inheritContextObjects = false)
        {
            var child = new DescriptionResolveContext
            {
                LocaleCode = LocaleCode,
                Mode = Mode,
                Culture = Culture,
                ContextPrefix = ContextPrefix,
                IsExternalModContent = IsExternalModContent,
                PositionalArguments = Array.Empty<object>()
            };
            if (inheritScopedValues)
            {
                foreach (var kv in _scopedValues)
                    child._scopedValues[kv.Key] = kv.Value;
            }
            if (inheritContextObjects)
            {
                foreach (var kv in _objects)
                    child._objects[kv.Key] = kv.Value;
            }
            return child;
        }

        public static DescriptionResolveContext CreateChildScopeFrom(IDescriptionResolveContext parent)
        {
            if (parent is DescriptionResolveContext concrete)
                return concrete.CreateChildScope(inheritScopedValues: false, inheritContextObjects: false);

            return new DescriptionResolveContext
            {
                LocaleCode = parent?.LocaleCode ?? "zh-CN",
                Mode = parent?.Mode ?? ProjectionMode.Definition,
                Culture = parent?.Culture ?? CultureInfo.InvariantCulture,
                ContextPrefix = parent?.ContextPrefix ?? string.Empty,
                IsExternalModContent = parent?.IsExternalModContent ?? false,
                PositionalArguments = Array.Empty<object>()
            };
        }
    }
}
