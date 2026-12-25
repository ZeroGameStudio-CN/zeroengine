using System;
using System.Collections.Generic;
using System.Text;

namespace ZeroEngine.Description
{
    /// <summary>
    /// Unified single-pass compiler for `{namespace:path|opt=val}`, `{0}`, `{0:F1}`, `{amount}`,
    /// escaped braces (`{{` / `}}`), and host-registered legacy adapters (e.g. `&lt;TERM&gt;`, `&lt;buff=...&gt;`).
    /// Never delegates full strings to string.Format.
    /// </summary>
    public static class DescriptionCompiler
    {
        public static MessagePlan Compile(
            string template,
            DescriptionRegistry registry = null,
            MessageSchema schema = null)
        {
            if (string.IsNullOrEmpty(template))
                return MessagePlan.Empty;

            schema = schema ?? MessageSchema.Default;
            var diagnostics = new List<DescriptionDiagnostic>();
            string source = template;
            if (schema.MaxTemplateLength > 0 && source.Length > schema.MaxTemplateLength)
            {
                diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Error,
                    "template-too-long",
                    $"Template length {source.Length} exceeds limit {schema.MaxTemplateLength}.",
                    schema.SourceId,
                    0,
                    source.Length));
                source = source.Substring(0, schema.MaxTemplateLength);
            }

            var segments = new List<MessageSegment>();
            var semanticRefs = new List<SemanticRef>();
            var valueRefs = new List<ValueRef>();
            var inputHints = new List<DescriptionInputHintRef>();
            var literalBuf = new StringBuilder(Math.Min(source.Length, 256));
            int literalStart = 0;

            void FlushLiteral(int endOffset)
            {
                if (literalBuf.Length == 0) return;
                segments.Add(new MessageSegment(literalBuf.ToString(), literalStart, endOffset - literalStart));
                literalBuf.Clear();
            }

            IReadOnlyList<ILegacySyntaxAdapter> legacyAdapters =
                schema.AllowLegacySyntax && registry != null ? registry.LegacyAdapters : Array.Empty<ILegacySyntaxAdapter>();

            int i = 0;
            while (i < source.Length)
            {
                char ch = source[i];

                // 0. TMP <noparse>...</noparse> verbatim passthrough (supports nested and multi-line tags)
                if (ch == '<' && schema.RespectNoParseTags &&
                    StartsWithOrdinalIgnoreCase(source, i, "<noparse>"))
                {
                    if (literalBuf.Length == 0) literalStart = i;
                    int depth = 1;
                    int scan = i + 9;
                    while (scan < source.Length && depth > 0)
                    {
                        if (source[scan] == '<')
                        {
                            if (StartsWithOrdinalIgnoreCase(source, scan, "<noparse>"))
                            {
                                depth++;
                                scan += 9;
                                continue;
                            }
                            if (StartsWithOrdinalIgnoreCase(source, scan, "</noparse>"))
                            {
                                depth--;
                                scan += 10;
                                continue;
                            }
                        }
                        scan++;
                    }
                    literalBuf.Append(source, i, scan - i);
                    i = scan;
                    continue;
                }

                // 1. Escaped braces {{ or }} (preserved literally in LegacyCompatible mode)
                if (ch == '{' && i + 1 < source.Length && source[i + 1] == '{')
                {
                    if (literalBuf.Length == 0) literalStart = i;
                    if (schema.PreserveUnresolvedTokens)
                        literalBuf.Append("{{");
                    else
                        literalBuf.Append('{');
                    i += 2;
                    continue;
                }

                if (ch == '}' && i + 1 < source.Length && source[i + 1] == '}')
                {
                    if (literalBuf.Length == 0) literalStart = i;
                    if (schema.PreserveUnresolvedTokens)
                        literalBuf.Append("}}");
                    else
                        literalBuf.Append('}');
                    i += 2;
                    continue;
                }

                // 2. Unmatched closing brace
                if (ch == '}')
                {
                    if (!schema.PreserveUnresolvedTokens)
                    {
                        diagnostics.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "unmatched-close-brace",
                            "Unexpected '}' without matching '{'.",
                            schema.SourceId,
                            i,
                            1));
                    }
                    if (literalBuf.Length == 0) literalStart = i;
                    literalBuf.Append('}');
                    i++;
                    continue;
                }

                // 3. Modern brace token: {namespace:path|opt=val}, {0}, {amount}, {ko:...}, {fr:...}, {plural:...}, {input:...}
                if (ch == '{')
                {
                    bool allowNestedBraces = StartsWithOrdinalIgnoreCase(source, i + 1, "plural:");
                    int close = FindMatchingCloseBrace(source, i + 1, allowNestedBraces);
                    if (close < 0)
                    {
                        if (!schema.PreserveUnresolvedTokens)
                        {
                            diagnostics.Add(new DescriptionDiagnostic(
                                DescriptionDiagnosticSeverity.Error,
                                "unclosed-brace",
                                "Unclosed '{' token.",
                                schema.SourceId,
                                i,
                                source.Length - i));
                        }
                        if (literalBuf.Length == 0) literalStart = i;
                        if (schema.PreserveUnresolvedTokens)
                        {
                            // Keep only this '{' literal so subsequent tags/tokens on the same line still parse.
                            literalBuf.Append('{');
                            i++;
                            continue;
                        }
                        literalBuf.Append(source, i, source.Length - i);
                        break;
                    }

                    int tokenLength = close - i + 1;
                    string rawToken = source.Substring(i, tokenLength);
                    string inner = source.Substring(i + 1, close - i - 1);
                    if (TryParseBraceToken(inner, rawToken, i, tokenLength, registry, schema, diagnostics, out var segment))
                    {
                        FlushLiteral(i);
                        segments.Add(segment);
                        if (segment.Kind == MessageSegmentKind.SemanticRef)
                            semanticRefs.Add(segment.SemanticRef);
                        else if (segment.Kind == MessageSegmentKind.ValueRef)
                            valueRefs.Add(segment.ValueRef);
                        else if (segment.Kind == MessageSegmentKind.InputHint)
                            inputHints.Add(segment.InputHint);
                        else if (segment.Kind == MessageSegmentKind.Plural && segment.Plural != null)
                        {
                            valueRefs.Add(new ValueRef(
                                segment.Plural.SlotId,
                                null,
                                segment.Plural.IsPositional,
                                segment.Plural.PositionalIndex));
                            CollectPluralBranchRefs(segment.Plural, registry, schema, semanticRefs, valueRefs, inputHints, diagnostics);
                        }
                        i = close + 1;
                        literalStart = i;
                        continue;
                    }

                    // On parse failure, keep literal text so UI degrades gracefully while diagnostic is recorded.
                    if (literalBuf.Length == 0) literalStart = i;
                    literalBuf.Append(source, i, tokenLength);
                    i = close + 1;
                    continue;
                }

                // 4. Host-registered legacy syntax adapters (e.g. <TERM>, <buff=Id>, <buffSeries=Enum>)
                if (legacyAdapters.Count > 0)
                {
                    bool matchedLegacy = false;
                    for (int a = 0; a < legacyAdapters.Count; a++)
                    {
                        if (!legacyAdapters[a].TryMatch(source, i, out int consumed, out var legacySegment) || consumed <= 0)
                            continue;

                        string rawLegacy = legacySegment.RawToken ?? source.Substring(i, consumed);
                        if (legacySegment.Kind == MessageSegmentKind.SemanticRef)
                        {
                            var canonical = registry != null ? registry.Canonicalize(legacySegment.SemanticRef) : legacySegment.SemanticRef;
                            if (!CheckNamespaceAllowed(canonical.Namespace, i, consumed, schema, diagnostics))
                                break;
                            legacySegment = new MessageSegment(canonical, i, consumed, rawLegacy);
                            FlushLiteral(i);
                            segments.Add(legacySegment);
                            semanticRefs.Add(canonical);
                        }
                        else if (legacySegment.Kind == MessageSegmentKind.ValueRef)
                        {
                            if (!CheckSlotAllowed(legacySegment.ValueRef.SlotId, i, consumed, schema, diagnostics))
                                break;
                            legacySegment = new MessageSegment(legacySegment.ValueRef, i, consumed, rawLegacy);
                            FlushLiteral(i);
                            segments.Add(legacySegment);
                            valueRefs.Add(legacySegment.ValueRef);
                        }
                        else
                        {
                            FlushLiteral(i);
                            segments.Add(legacySegment);
                        }

                        i += consumed;
                        literalStart = i;
                        matchedLegacy = true;
                        break;
                    }

                    if (matchedLegacy)
                        continue;
                }

                if (literalBuf.Length == 0) literalStart = i;
                literalBuf.Append(ch);
                i++;
            }

            FlushLiteral(source.Length);
            return new MessagePlan(source, segments, semanticRefs, valueRefs, diagnostics, schema.PreserveUnresolvedTokens, inputHints);
        }

        private static bool StartsWithOrdinalIgnoreCase(string text, int index, string prefix)
        {
            if (index < 0 || index + prefix.Length > text.Length) return false;
            return string.Compare(text, index, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0;
        }

        private static int FindMatchingCloseBrace(string text, int startIndex, bool allowNestedBraces = false)
        {
            int depth = 0;
            for (int idx = startIndex; idx < text.Length; idx++)
            {
                char c = text[idx];
                if (c == '\r' || c == '\n') return -1;
                if (c == '{')
                {
                    if (!allowNestedBraces) return -1;
                    depth++;
                    continue;
                }
                if (c == '}')
                {
                    if (depth == 0) return idx;
                    depth--;
                }
            }
            return -1;
        }

        private static void CollectPluralBranchRefs(DescriptionPluralSpec plural, DescriptionRegistry registry, MessageSchema schema, List<SemanticRef> semanticRefs, List<ValueRef> valueRefs, List<DescriptionInputHintRef> inputHints, List<DescriptionDiagnostic> diagnostics)
        {
            var seenSem = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { plural.SlotId };
            var seenInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var branch in plural.Branches.Values)
            {
                if (string.IsNullOrEmpty(branch) || branch.IndexOf('{') < 0) continue;
                var sub = Compile(branch, registry, schema);
                diagnostics.AddRange(sub.Diagnostics);
                foreach (var sr in sub.SemanticRefs) if (seenSem.Add(sr.CanonicalKey)) semanticRefs.Add(sr);
                foreach (var vr in sub.ValueRefs) if (seenSlots.Add(vr.SlotId)) valueRefs.Add(vr);
                foreach (var ih in sub.InputHints) if (seenInputs.Add(ih.ActionId)) inputHints.Add(ih);
            }
        }

        private static bool TryParseBraceToken(
            string inner,
            string rawToken,
            int offset,
            int length,
            DescriptionRegistry registry,
            MessageSchema schema,
            List<DescriptionDiagnostic> diagnostics,
            out MessageSegment segment)
        {
            segment = default;
            bool recordSyntaxDiagnostics = !schema.PreserveUnresolvedTokens;
            string trimmed = inner.Trim();
            if (trimmed.Length == 0)
            {
                if (recordSyntaxDiagnostics)
                {
                    diagnostics.Add(new DescriptionDiagnostic(
                        DescriptionDiagnosticSeverity.Error,
                        "empty-token",
                        "Empty '{}' placeholder.",
                        schema.SourceId,
                        offset,
                        length));
                }
                return false;
            }

            // Split main spec from |key=value options (supports \| escape).
            var parts = SplitUnescaped(trimmed, '|');
            string head = parts[0].Trim();
            Dictionary<string, string> options = null;
            string surfaceText = null;
            string formatOption = null;

            for (int p = 1; p < parts.Count; p++)
            {
                string rawOpt = parts[p];
                int eq = rawOpt.IndexOf('=');
                if (eq <= 0)
                {
                    if (recordSyntaxDiagnostics)
                    {
                        diagnostics.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "invalid-option",
                            $"Token option '{rawOpt}' must use key=value syntax.",
                            schema.SourceId,
                            offset,
                            length));
                    }
                    return false;
                }

                string optKey = rawOpt.Substring(0, eq).Trim();
                string optVal = rawOpt.Substring(eq + 1);
                options = options ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                options[optKey] = optVal;

                if (StringComparer.OrdinalIgnoreCase.Equals(optKey, "text"))
                {
                    if (schema.EnforceSafeSurfaceText && ContainsMarkupCharacters(optVal))
                    {
                        diagnostics.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "unsafe-surface-text",
                            $"Surface form override '{optVal}' cannot contain '<' or '>'.",
                            schema.SourceId,
                            offset,
                            length));
                        return false;
                    }
                    surfaceText = optVal;
                }
                else if (StringComparer.OrdinalIgnoreCase.Equals(optKey, "fmt") ||
                         StringComparer.OrdinalIgnoreCase.Equals(optKey, "format"))
                {
                    formatOption = optVal.Trim();
                }
            }

            int colon = head.IndexOf(':');
            if (colon > 0)
            {
                string left = head.Substring(0, colon).Trim();
                string right = head.Substring(colon + 1).Trim();

                // Positional numeric format placeholder: {0:0}, {0:F1}, {1:P0}
                if (int.TryParse(left, out int posIndex) && posIndex >= 0)
                {
                    var vref = new ValueRef(left, right, isPositional: true, positionalIndex: posIndex, options: options);
                    segment = new MessageSegment(vref, offset, length, rawToken);
                    return true;
                }

                if (right.Length == 0)
                {
                    if (recordSyntaxDiagnostics)
                    {
                        diagnostics.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "missing-token-id",
                            $"Token '{head}' is missing an identifier after ':'.",
                            schema.SourceId,
                            offset,
                            length));
                    }
                    return false;
                }

                // Inline grammar directives: {ko:을/를} or {fr:de}
                if (StringComparer.OrdinalIgnoreCase.Equals(left, "ko") || StringComparer.OrdinalIgnoreCase.Equals(left, "fr"))
                {
                    bool isKo = StringComparer.OrdinalIgnoreCase.Equals(left, "ko");
                    if (!(isKo ? DescriptionGrammarEvaluator.IsSupportedKoreanSpec(right) : DescriptionGrammarEvaluator.IsSupportedFrenchSpec(right)))
                    {
                        if (recordSyntaxDiagnostics)
                            diagnostics.Add(new DescriptionDiagnostic(DescriptionDiagnosticSeverity.Error, "invalid-grammar-directive", $"Unsupported {(isKo ? "Korean particle" : "French elision")} specification '{right}'.", schema.SourceId, offset, length));
                        return false;
                    }
                    segment = new MessageSegment(new DescriptionGrammarDirective(isKo ? DescriptionGrammarKind.KoreanParticle : DescriptionGrammarKind.FrenchElision, right), offset, length, rawToken);
                    return true;
                }

                // CLDR plural branch selection: {plural:0|one=# hit|other=# hits}
                if (StringComparer.OrdinalIgnoreCase.Equals(left, "plural"))
                {
                    if (options == null || options.Count == 0)
                    {
                        if (recordSyntaxDiagnostics)
                            diagnostics.Add(new DescriptionDiagnostic(DescriptionDiagnosticSeverity.Error, "invalid-plural-branches", $"Plural token '{{plural:{right}}}' requires branch options (e.g. |one=...|other=...).", schema.SourceId, offset, length));
                        return false;
                    }
                    if (!options.ContainsKey("other") && recordSyntaxDiagnostics)
                        diagnostics.Add(new DescriptionDiagnostic(DescriptionDiagnosticSeverity.Error, "missing-plural-other-branch", $"Plural token '{{plural:{right}}}' must define a fallback 'other=...' branch.", schema.SourceId, offset, length));

                    int fmtColon = right.IndexOf(':');
                    string slotSpec = fmtColon > 0 ? right.Substring(0, fmtColon).Trim() : right;
                    bool isPos = int.TryParse(slotSpec, out int pluralPosIdx) && pluralPosIdx >= 0;
                    if (!isPos && !CheckSlotAllowed(slotSpec, offset, length, schema, diagnostics)) return false;
                    segment = new MessageSegment(new DescriptionPluralSpec(slotSpec, isPos, isPos ? pluralPosIdx : -1, options), offset, length, rawToken);
                    return true;
                }

                // Dynamic input binding hint: {input:expand|fallback=[Alt]}
                if (StringComparer.OrdinalIgnoreCase.Equals(left, "input"))
                {
                    string fb = null;
                    options?.TryGetValue("fallback", out fb);
                    segment = new MessageSegment(new DescriptionInputHintRef(right, fb), offset, length, rawToken);
                    return true;
                }

                // Declarative value slot: {value:buff.duration} or {val:buff.duration|fmt=0.#}
                if (StringComparer.OrdinalIgnoreCase.Equals(left, "value") ||
                    StringComparer.OrdinalIgnoreCase.Equals(left, "val"))
                {
                    if (!CheckSlotAllowed(right, offset, length, schema, diagnostics))
                        return false;

                    var vref = new ValueRef(right, formatOption, isPositional: false, positionalIndex: -1, options: options);
                    segment = new MessageSegment(vref, offset, length, rawToken);
                    return true;
                }

                // Generic semantic reference: {namespace:path|text=...}
                if (!IsValidNamespaceIdentifier(left))
                {
                    if (recordSyntaxDiagnostics)
                    {
                        diagnostics.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "invalid-namespace",
                            $"Invalid token namespace '{left}'.",
                            schema.SourceId,
                            offset,
                            length));
                    }
                    return false;
                }

                var rawRef = new SemanticRef(left, right, surfaceText, options);
                var canonicalRef = registry != null ? registry.Canonicalize(rawRef) : rawRef;
                if (!CheckNamespaceAllowed(canonicalRef.Namespace, offset, length, schema, diagnostics))
                    return false;

                segment = new MessageSegment(canonicalRef, offset, length, rawToken);
                return true;
            }

            // Positional placeholder without format: {0}, {1}
            if (int.TryParse(head, out int bareIndex) && bareIndex >= 0)
            {
                var vref = new ValueRef(head, formatOption, isPositional: true, positionalIndex: bareIndex, options: options);
                segment = new MessageSegment(vref, offset, length, rawToken);
                return true;
            }

            // Named value placeholder compatibility: {item}, {amount}, {cost}
            if (IsValidSlotIdentifier(head))
            {
                if (!CheckSlotAllowed(head, offset, length, schema, diagnostics))
                    return false;
                var vref = new ValueRef(head, formatOption, isPositional: false, positionalIndex: -1, options: options);
                segment = new MessageSegment(vref, offset, length, rawToken);
                return true;
            }

            if (recordSyntaxDiagnostics)
            {
                diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Error,
                    "invalid-token-syntax",
                    $"Unrecognized token syntax '{{{inner}}}'.",
                    schema.SourceId,
                    offset,
                    length));
            }
            return false;
        }

        private static bool CheckNamespaceAllowed(
            string @namespace,
            int offset,
            int length,
            MessageSchema schema,
            List<DescriptionDiagnostic> diagnostics)
        {
            if (!schema.RestrictNamespaces) return true;
            if (schema.AllowedNamespaces != null && schema.AllowedNamespaces.Contains(@namespace)) return true;

            diagnostics.Add(new DescriptionDiagnostic(
                DescriptionDiagnosticSeverity.Error,
                "disallowed-namespace",
                $"Namespace '{@namespace}' is not permitted by the active message schema.",
                schema.SourceId,
                offset,
                length));
            return false;
        }

        private static bool CheckSlotAllowed(
            string slotId,
            int offset,
            int length,
            MessageSchema schema,
            List<DescriptionDiagnostic> diagnostics)
        {
            if (!schema.RestrictValueSlots) return true;
            if (schema.AllowedValueSlots != null && schema.AllowedValueSlots.Contains(slotId)) return true;

            diagnostics.Add(new DescriptionDiagnostic(
                DescriptionDiagnosticSeverity.Error,
                "disallowed-value-slot",
                $"Value slot '{slotId}' is not permitted by the active message schema.",
                schema.SourceId,
                offset,
                length));
            return false;
        }

        private static List<string> SplitUnescaped(string text, char separator)
        {
            var result = new List<string>();
            var current = new StringBuilder(text.Length);
            int braceDepth = 0;
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\\' && i + 1 < text.Length && (text[i + 1] == separator || text[i + 1] == '\\'))
                {
                    current.Append(text[i + 1]);
                    i++;
                    continue;
                }
                if (c == '{') braceDepth++;
                else if (c == '}' && braceDepth > 0) braceDepth--;

                if (c == separator && braceDepth == 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    continue;
                }
                current.Append(c);
            }
            result.Add(current.ToString());
            return result;
        }

        private static bool ContainsMarkupCharacters(string text)
        {
            for (int i = 0; i < text.Length; i++)
                if (text[i] == '<' || text[i] == '>')
                    return true;
            return false;
        }

        private static bool IsValidNamespaceIdentifier(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (i > 0 && ((c >= '0' && c <= '9') || c == '_' || c == '-'));
                if (!ok) return false;
            }
            return true;
        }

        private static bool IsValidSlotIdentifier(string value)
        {
            if (string.IsNullOrEmpty(value)) return false;
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                          (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
                if (!ok) return false;
            }
            return true;
        }
    }
}
