using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZeroEngine.Description
{
    public sealed class DescriptionEngineOptions
    {
        public int MaxExpansionDepth { get; set; } = 3;
        public int MaxGlossaryEntries { get; set; } = 16;
        public int MaxCachedPlans { get; set; } = 2048;
        public int MaxCachedTemplateChars { get; set; } = 512 * 1024;
    }

    public sealed class DescriptionComposeInput
    {
        public DescriptionHeader Header { get; set; }
        public IReadOnlyList<DescriptionChip> Chips { get; set; } = Array.Empty<DescriptionChip>();
        public ResolvedMessage Summary { get; set; } = ResolvedMessage.Empty;
        public IReadOnlyList<DescriptionSection> Sections { get; set; } = Array.Empty<DescriptionSection>();
        public IReadOnlyList<ResolvedMessage> ExtraMessages { get; set; } = Array.Empty<ResolvedMessage>();
        public DependencySet ExtraDependencies { get; set; } = DependencySet.Empty;
        public IReadOnlyList<DescriptionDiagnostic> ExtraDiagnostics { get; set; } = Array.Empty<DescriptionDiagnostic>();
        public bool? HasExpandableDetailsHint { get; set; }
    }

    /// <summary>
    /// Stateless, re-entrant core engine exposing the three frozen operations:
    /// Compile, Resolve, and Compose.
    /// </summary>
    public sealed class DescriptionEngine
    {
        private readonly DescriptionRegistry _registry;
        private readonly DescriptionEngineOptions _options;
        private readonly Dictionary<string, MessagePlan> _planCache =
            new Dictionary<string, MessagePlan>(StringComparer.Ordinal);
        private readonly Dictionary<string, MessagePlan> _legacyPlanCache =
            new Dictionary<string, MessagePlan>(StringComparer.Ordinal);
        private int _cachedTemplateChars;
        private readonly object _cacheLock = new object();

        public DescriptionEngine(DescriptionRegistry registry, DescriptionEngineOptions options = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _options = options ?? new DescriptionEngineOptions();
        }

        public DescriptionRegistry Registry => _registry;
        public DescriptionEngineOptions Options => _options;

        public int CachedPlanCount
        {
            get
            {
                lock (_cacheLock)
                    return _planCache.Count + _legacyPlanCache.Count;
            }
        }

        public void ClearPlanCache()
        {
            lock (_cacheLock)
            {
                _planCache.Clear();
                _legacyPlanCache.Clear();
                _cachedTemplateChars = 0;
            }
        }

        /// <summary>Core op 1: Compile a localized template into a cacheable immutable MessagePlan.</summary>
        public MessagePlan Compile(string template, MessageSchema schema = null)
        {
            if (string.IsNullOrEmpty(template))
                return MessagePlan.Empty;

            var effectiveSchema = schema ?? MessageSchema.Default;
            bool isDefaultSchema = schema == null || ReferenceEquals(schema, MessageSchema.Default);
            bool isLegacySchema = ReferenceEquals(schema, MessageSchema.LegacyCompatible);
            bool withinLengthCap = effectiveSchema.MaxTemplateLength <= 0 || template.Length <= effectiveSchema.MaxTemplateLength;
            bool withinCharBudget = _options.MaxCachedTemplateChars <= 0 || template.Length <= _options.MaxCachedTemplateChars;
            bool cacheable = (isDefaultSchema || isLegacySchema) && withinLengthCap && withinCharBudget;

            if (cacheable)
            {
                var targetCache = isLegacySchema ? _legacyPlanCache : _planCache;
                lock (_cacheLock)
                {
                    if (targetCache.TryGetValue(template, out var cached))
                        return cached;
                }
            }

            var plan = DescriptionCompiler.Compile(template, _registry, effectiveSchema);
            if (cacheable && _options.MaxCachedPlans > 0)
            {
                var targetCache = isLegacySchema ? _legacyPlanCache : _planCache;
                lock (_cacheLock)
                {
                    int totalCount = _planCache.Count + _legacyPlanCache.Count;
                    int maxChars = _options.MaxCachedTemplateChars;
                    if (totalCount >= _options.MaxCachedPlans ||
                        (maxChars > 0 && _cachedTemplateChars + template.Length > maxChars))
                    {
                        _planCache.Clear();
                        _legacyPlanCache.Clear();
                        _cachedTemplateChars = 0;
                    }
                    if (!targetCache.ContainsKey(template))
                        _cachedTemplateChars += template.Length;
                    targetCache[template] = plan;
                }
            }

            return plan;
        }

        /// <summary>
        /// Collects canonical semantic reference IDs (including aliases and nested glossary definitions)
        /// using the exact same compiler and registry as runtime resolution.
        /// </summary>
        public void CollectCanonicalReferences(
            string template,
            string namespaceFilter,
            ICollection<string> targetIds,
            IDescriptionResolveContext context = null,
            int maxDepth = 3,
            MessageSchema schema = null)
        {
            if (string.IsNullOrEmpty(template) || targetIds == null)
                return;

            var resolveContext = context ?? new DescriptionResolveContext();
            var emittedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var expandedDepthByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var activeStack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var collected = new List<string>();
            CollectCanonicalReferencesRecursive(
                template,
                namespaceFilter,
                collected,
                resolveContext,
                emittedKeys,
                expandedDepthByKey,
                activeStack,
                depth: 0,
                maxDepth: Math.Max(0, maxDepth),
                schema: schema);
            collected.Sort(StringComparer.Ordinal);
            for (int i = 0; i < collected.Count; i++)
                targetIds.Add(collected[i]);
        }

        private void CollectCanonicalReferencesRecursive(
            string template,
            string namespaceFilter,
            ICollection<string> targetIds,
            IDescriptionResolveContext context,
            HashSet<string> emittedKeys,
            Dictionary<string, int> expandedDepthByKey,
            HashSet<string> activeStack,
            int depth,
            int maxDepth,
            MessageSchema schema)
        {
            if (string.IsNullOrEmpty(template)) return;
            var plan = Compile(template, schema);
            for (int i = 0; i < plan.SemanticRefs.Count; i++)
            {
                var reference = _registry.Canonicalize(plan.SemanticRefs[i]);
                if (!reference.IsValid) continue;

                string key = BuildGlossaryDedupKey(reference);
                if (emittedKeys.Add(key) &&
                    (string.IsNullOrEmpty(namespaceFilter) ||
                     StringComparer.OrdinalIgnoreCase.Equals(reference.Namespace, namespaceFilter)))
                {
                    targetIds.Add(reference.Id);
                }

                if (depth >= maxDepth) continue;
                if (activeStack.Contains(key)) continue;
                if (expandedDepthByKey.TryGetValue(key, out int previousDepth) && depth >= previousDepth)
                    continue;

                if (_registry.TryResolve(reference, context, out var resolved) &&
                    resolved != null &&
                    resolved.ExpandNestedRefs &&
                    !string.IsNullOrWhiteSpace(resolved.DefinitionTemplate))
                {
                    expandedDepthByKey[key] = depth;
                    activeStack.Add(key);
                    try
                    {
                        var childCtx = resolved.ChildContextFactory != null
                            ? resolved.ChildContextFactory(context) ?? context
                            : context;
                        CollectCanonicalReferencesRecursive(
                            resolved.DefinitionTemplate,
                            namespaceFilter,
                            targetIds,
                            childCtx,
                            emittedKeys,
                            expandedDepthByKey,
                            activeStack,
                            depth + 1,
                            maxDepth,
                            schema: schema);
                    }
                    finally
                    {
                        activeStack.Remove(key);
                    }
                }
            }
        }

        /// <summary>Core op 2: Resolve a compiled MessagePlan into spans, optional lazy glossary, and dependencies.</summary>
        public ResolvedMessage Resolve(
            MessagePlan plan,
            IDescriptionResolveContext context,
            DescriptionPresentationPolicy policy = null)
        {
            if (plan == null || plan.Segments.Count == 0)
                return ResolvedMessage.Empty;

            context = context ?? new DescriptionResolveContext();
            int maxDepth = policy != null ? Math.Min(_options.MaxExpansionDepth, policy.MaxGlossaryDepth) : _options.MaxExpansionDepth;
            int maxEntries = policy != null ? Math.Min(_options.MaxGlossaryEntries, policy.MaxGlossaryEntries) : _options.MaxGlossaryEntries;
            var state = new ResolutionState(maxDepth, maxEntries, policy);
            for (int i = 0; i < plan.Diagnostics.Count; i++)
                state.Diagnostics.Add(plan.Diagnostics[i]);

            var spans = ResolvePlanInternal(plan, context, state, depth: 0);
            return new ResolvedMessage(
                spans,
                state.Glossary,
                new DependencySet(state.Dependencies),
                state.Diagnostics,
                state.HasExpandableReferences);
        }

        /// <summary>Core op 3: Compose header, chips, summary, sections, and deduplicated glossary into an immutable document.</summary>
        public DescriptionDocument Compose(DescriptionComposeInput input, DescriptionPresentationPolicy policy = null)
        {
            if (input == null)
                return DescriptionDocument.Empty;

            var summary = input.Summary ?? ResolvedMessage.Empty;
            var glossary = new List<GlossaryEntry>();
            var glossaryIndexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var dependencies = new List<DependencyKey>();
            var diagnostics = new List<DescriptionDiagnostic>();
            bool hasExpandable = input.HasExpandableDetailsHint ?? false;
            int maxGlossary = policy != null ? Math.Min(_options.MaxGlossaryEntries, policy.MaxGlossaryEntries) : _options.MaxGlossaryEntries;

            void CollectMessage(ResolvedMessage msg)
            {
                if (msg == null) return;
                if (msg.HasExpandableReferences) hasExpandable = true;
                for (int i = 0; i < msg.Glossary.Count; i++)
                {
                    var entry = msg.Glossary[i];
                    if (policy != null && (!policy.IncludeGlossary ||
                        !policy.AllowsGlossaryNamespace(entry.Reference.Namespace) ||
                        !policy.AllowsGlossarySalience(entry.Salience)))
                        continue;
                    string key = BuildGlossaryDedupKey(entry.Reference);
                    if (glossaryIndexByKey.TryGetValue(key, out int existingIdx))
                    {
                        var existing = glossary[existingIdx];
                        if (existing != null && entry.Depth < existing.Depth)
                        {
                            glossary[existingIdx] = new GlossaryEntry(
                                existing.Reference,
                                existing.DisplayName,
                                existing.SemanticRole,
                                existing.DefinitionSpans,
                                existing.PlainDefinition,
                                existing.BadgeText,
                                existing.Salience,
                                entry.Depth);
                        }
                        continue;
                    }
                    if (glossary.Count >= maxGlossary) continue;
                    glossaryIndexByKey[key] = glossary.Count;
                    glossary.Add(entry);
                }
                for (int i = 0; i < msg.Dependencies.Keys.Count; i++)
                    dependencies.Add(msg.Dependencies.Keys[i]);
                for (int i = 0; i < msg.Diagnostics.Count; i++)
                    diagnostics.Add(msg.Diagnostics[i]);
            }

            CollectMessage(summary);
            if (input.ExtraMessages != null)
            {
                for (int i = 0; i < input.ExtraMessages.Count; i++)
                    CollectMessage(input.ExtraMessages[i]);
            }

            if (input.ExtraDependencies != null)
            {
                for (int i = 0; i < input.ExtraDependencies.Keys.Count; i++)
                    dependencies.Add(input.ExtraDependencies.Keys[i]);
            }

            if (input.ExtraDiagnostics != null)
            {
                for (int i = 0; i < input.ExtraDiagnostics.Count; i++)
                    diagnostics.Add(input.ExtraDiagnostics[i]);
            }

            var sections = input.Sections ?? Array.Empty<DescriptionSection>();
            if (!hasExpandable)
            {
                for (int i = 0; i < sections.Count; i++)
                {
                    if (sections[i].Visibility == SectionVisibility.Expanded && sections[i].HasContent)
                    {
                        hasExpandable = true;
                        break;
                    }
                }
            }

            return new DescriptionDocument(
                input.Header,
                input.Chips ?? Array.Empty<DescriptionChip>(),
                summary.Spans,
                sections,
                glossary,
                dependencies.Count == 0 ? DependencySet.Empty : new DependencySet(dependencies),
                diagnostics,
                canExpand: hasExpandable || glossary.Count > 0);
        }

        private List<InlineSpan> ResolvePlanInternal(
            MessagePlan plan,
            IDescriptionResolveContext context,
            ResolutionState state,
            int depth,
            bool collectGlossary = true,
            bool allowNewGlossaryEntries = true)
        {
            bool preserveUnresolved = plan.PreserveUnresolvedTokens;
            var spans = new List<InlineSpan>(plan.Segments.Count);
            List<(int spanIndex, DescriptionGrammarDirective directive)> pendingGrammar = null;

            for (int i = 0; i < plan.Segments.Count; i++)
            {
                var segment = plan.Segments[i];
                switch (segment.Kind)
                {
                    case MessageSegmentKind.Literal:
                        spans.Add(new InlineSpan(InlineSpanKind.Plain, segment.Literal));
                        break;

                    case MessageSegmentKind.SemanticRef:
                        ResolveSemanticSegment(segment, context, state, depth, spans, collectGlossary, preserveUnresolved, allowNewGlossaryEntries);
                        break;

                    case MessageSegmentKind.ValueRef:
                        ResolveValueSegment(segment, context, state, spans, preserveUnresolved);
                        break;

                    case MessageSegmentKind.GrammarDirective:
                        pendingGrammar = pendingGrammar ?? new List<(int, DescriptionGrammarDirective)>();
                        pendingGrammar.Add((spans.Count, segment.GrammarDirective));
                        spans.Add(new InlineSpan(InlineSpanKind.Plain, string.Empty));
                        break;

                    case MessageSegmentKind.Plural:
                        ResolvePluralSegment(segment, context, state, depth, spans, collectGlossary, preserveUnresolved, allowNewGlossaryEntries);
                        break;

                    case MessageSegmentKind.InputHint:
                        ResolveInputHintSegment(segment, context, state, spans);
                        break;
                }
            }

            if (pendingGrammar != null)
            {
                ResolvePendingGrammarDirectives(spans, pendingGrammar);
            }

            return spans;
        }

        private static void ResolvePendingGrammarDirectives(List<InlineSpan> spans, List<(int spanIndex, DescriptionGrammarDirective directive)> pending)
        {
            var dirs = new HashSet<int>();
            foreach (var p in pending) dirs.Add(p.spanIndex);
            foreach (var (idx, dir) in pending)
            {
                string adj = string.Empty;
                int step = dir.Kind == DescriptionGrammarKind.KoreanParticle ? -1 : 1;
                for (int k = idx + step; k >= 0 && k < spans.Count; k += step)
                    if (!dirs.Contains(k) && !string.IsNullOrWhiteSpace(spans[k].Text)) { adj = spans[k].Text; break; }
                string resolved = dir.Kind == DescriptionGrammarKind.KoreanParticle
                    ? DescriptionGrammarEvaluator.EvaluateKoreanParticle(adj, dir.Spec)
                    : DescriptionGrammarEvaluator.EvaluateFrenchElision(adj, dir.Spec);
                spans[idx] = new InlineSpan(InlineSpanKind.Plain, resolved);
            }
        }

        private void ResolvePluralSegment(MessageSegment segment, IDescriptionResolveContext context, ResolutionState state, int depth, List<InlineSpan> targetSpans, bool collectGlossary, bool preserveUnresolved, bool allowNewGlossaryEntries)
        {
            var spec = segment.Plural;
            if (spec == null || !spec.IsValid) return;
            var resolved = EvaluateValueRef(new MessageSegment(new ValueRef(spec.SlotId, null, spec.IsPositional, spec.PositionalIndex), segment.Offset, segment.Length, segment.RawToken), context, state, preserveUnresolved, out bool keepRaw);
            if (keepRaw) { targetSpans.Add(new InlineSpan(InlineSpanKind.Plain, segment.RawToken)); return; }

            string branch = spec.SelectBranch(resolved.Availability == ValueAvailability.Known ? resolved.NumericValue : 0d, context.LocaleCode);
            if (string.IsNullOrEmpty(branch)) return;
            string expanded = branch.IndexOf('#') >= 0 ? branch.Replace("#", spec.IsPositional ? "{" + spec.PositionalIndex + "}" : "{value:" + spec.SlotId + "}") : branch;
            if (expanded.IndexOf('{') < 0 && expanded.IndexOf('<') < 0) { targetSpans.Add(new InlineSpan(InlineSpanKind.Plain, expanded)); return; }

            var branchSpans = ResolvePlanInternal(Compile(expanded, preserveUnresolved ? MessageSchema.LegacyCompatible : null), context, state, depth, collectGlossary, allowNewGlossaryEntries);
            targetSpans.AddRange(branchSpans);
        }

        private void ResolveInputHintSegment(MessageSegment segment, IDescriptionResolveContext context, ResolutionState state, List<InlineSpan> targetSpans)
        {
            var hint = segment.InputHint;
            string text = (context.TryGetContextObject<IInputHintResolver>("input.resolver", out var cr) && cr != null && cr.TryResolveInputHint(hint.ActionId, context, out string s1) && !string.IsNullOrEmpty(s1)) ? s1
                : (_registry.InputHintResolver != null && _registry.InputHintResolver.TryResolveInputHint(hint.ActionId, context, out string s2) && !string.IsNullOrEmpty(s2)) ? s2
                : hint.FallbackLabel;
            state.Dependencies.Add(new DependencyKey("input", hint.ActionId));
            targetSpans.Add(new InlineSpan(InlineSpanKind.Emphasis, text, "input.hint"));
        }

        private void ResolveSemanticSegment(
            MessageSegment segment,
            IDescriptionResolveContext context,
            ResolutionState state,
            int depth,
            List<InlineSpan> targetSpans,
            bool collectGlossary,
            bool preserveUnresolved,
            bool allowNewGlossaryEntries = true)
        {
            var reference = segment.SemanticRef;
            if (!_registry.TryResolve(reference, context, out var resolved) || resolved == null)
            {
                if (preserveUnresolved && !string.IsNullOrEmpty(segment.RawToken))
                {
                    targetSpans.Add(new InlineSpan(InlineSpanKind.Plain, segment.RawToken));
                    return;
                }

                state.Diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Warning,
                    "unresolved-semantic-ref",
                    $"Semantic reference '{reference.CanonicalKey}' could not be resolved.",
                    null));
                string fallback = !string.IsNullOrEmpty(reference.SurfaceText)
                    ? reference.SurfaceText
                    : reference.Id;
                targetSpans.Add(new InlineSpan(InlineSpanKind.Plain, fallback));
                return;
            }

            state.Dependencies.Add(new DependencyKey("locale", context.LocaleCode ?? string.Empty));
            state.Dependencies.Add(new DependencyKey(resolved.CanonicalRef.Namespace, resolved.CanonicalRef.Id));
            for (int i = 0; i < resolved.Dependencies.Count; i++)
                state.Dependencies.Add(resolved.Dependencies[i]);

            string inlineText = !string.IsNullOrEmpty(reference.SurfaceText)
                ? reference.SurfaceText
                : resolved.DisplayName;
            targetSpans.Add(new InlineSpan(
                InlineSpanKind.SemanticRef,
                inlineText,
                resolved.SemanticRole,
                resolved.CanonicalRef,
                null,
                resolved.WrapInBrackets));

            if (!collectGlossary || !resolved.ExpandInGlossary || string.IsNullOrWhiteSpace(resolved.DefinitionTemplate))
                return;

            bool allowedByPolicy = state.Policy == null ||
                (state.Policy.AllowsGlossaryNamespace(resolved.CanonicalRef.Namespace) &&
                 state.Policy.AllowsGlossarySalience(resolved.Salience));
            if (allowedByPolicy)
                state.HasExpandableReferences = true;

            // True lazy skip: when folded/summary policy disables glossary expansion, never compile or recurse!
            if (state.Policy != null && (!state.Policy.IncludeGlossary || !allowedByPolicy))
                return;

            string dedupKey = BuildGlossaryDedupKey(resolved.CanonicalRef);
            if (state.ActiveStack.Contains(dedupKey))
            {
                state.Diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Warning,
                    "cyclic-semantic-ref",
                    $"Cycle detected expanding semantic reference '{dedupKey}'."));
                return;
            }

            IDescriptionResolveContext defContext = resolved.ChildContextFactory != null
                ? resolved.ChildContextFactory(context) ?? context
                : context;

            if (state.ExpandedDepthByKey.TryGetValue(dedupKey, out int previousDepth))
            {
                if (depth < previousDepth)
                {
                    state.ExpandedDepthByKey[dedupKey] = depth;
                    // Update recorded GlossaryEntry.Depth in-place to the shallowest effective depth
                    // while preserving first-appearance index so subsequent policy re-projection keeps top-level refs.
                    if (state.GlossaryIndexByKey.TryGetValue(dedupKey, out int existingIdx) &&
                        existingIdx >= 0 && existingIdx < state.Glossary.Count)
                    {
                        var existing = state.Glossary[existingIdx];
                        if (existing != null && depth + 1 < existing.Depth)
                        {
                            state.Glossary[existingIdx] = new GlossaryEntry(
                                existing.Reference,
                                existing.DisplayName,
                                existing.SemanticRole,
                                existing.DefinitionSpans,
                                existing.PlainDefinition,
                                existing.BadgeText,
                                existing.Salience,
                                depth + 1);
                        }
                    }

                    // Order-independent re-expansion: expand omitted descendants AND propagate shallower depth
                    // to already-registered descendants even when glossary entry capacity is already full.
                    bool canExpandDeeperNow = resolved.ExpandNestedRefs &&
                        depth + 1 < state.MaxDepth;
                    if (canExpandDeeperNow)
                    {
                        bool allowNewDescendants = allowNewGlossaryEntries && state.Glossary.Count < state.MaxEntries;
                        state.ActiveStack.Add(dedupKey);
                        try
                        {
                            var defPlan = Compile(resolved.DefinitionTemplate, preserveUnresolved ? MessageSchema.LegacyCompatible : null);
                            ResolvePlanInternal(defPlan, defContext, state, depth + 1, collectGlossary: true, allowNewGlossaryEntries: allowNewDescendants);
                        }
                        finally
                        {
                            state.ActiveStack.Remove(dedupKey);
                        }
                    }
                }
                return;
            }

            if (!allowNewGlossaryEntries)
                return;

            if (state.Glossary.Count >= state.MaxEntries)
            {
                state.Diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Info,
                    "glossary-limit-reached",
                    $"Glossary entry cap ({state.MaxEntries}) reached; skipped '{dedupKey}'."));
                return;
            }

            state.ExpandedDepthByKey[dedupKey] = depth;
            // Reserve slot in first-appearance order before expanding nested definitions.
            int insertIndex = state.Glossary.Count;
            state.GlossaryIndexByKey[dedupKey] = insertIndex;
            state.Glossary.Add(null);

            IReadOnlyList<InlineSpan> defSpans;
            if (resolved.ExpandNestedRefs)
            {
                bool expandDeeper = depth + 1 < state.MaxDepth;
                if (!expandDeeper)
                {
                    state.Diagnostics.Add(new DescriptionDiagnostic(
                        DescriptionDiagnosticSeverity.Info,
                        "glossary-depth-limit",
                        $"Expansion depth cap ({state.MaxDepth}) reached at '{dedupKey}'."));
                }

                state.ActiveStack.Add(dedupKey);
                try
                {
                    var defPlan = Compile(resolved.DefinitionTemplate, preserveUnresolved ? MessageSchema.LegacyCompatible : null);
                    // Even at max glossary depth, resolve inline semantic tags to display names so raw markup never leaks.
                    defSpans = ResolvePlanInternal(defPlan, defContext, state, depth + 1, collectGlossary: expandDeeper);
                }
                finally
                {
                    state.ActiveStack.Remove(dedupKey);
                }
            }
            else
            {
                defSpans = new[] { new InlineSpan(InlineSpanKind.Plain, resolved.DefinitionTemplate) };
            }

            state.Glossary[insertIndex] = new GlossaryEntry(
                resolved.CanonicalRef,
                resolved.DisplayName,
                resolved.SemanticRole,
                defSpans,
                FlattenSpans(defSpans),
                resolved.BadgeText,
                resolved.Salience,
                depth + 1);
        }

        private void ResolveValueSegment(
            MessageSegment segment,
            IDescriptionResolveContext context,
            ResolutionState state,
            List<InlineSpan> targetSpans,
            bool preserveUnresolved)
        {
            var reference = segment.ValueRef;
            ResolvedValue resolved = EvaluateValueRef(segment, context, state, preserveUnresolved, out bool keepRaw);
            if (keepRaw)
            {
                targetSpans.Add(new InlineSpan(InlineSpanKind.Plain, segment.RawToken));
                return;
            }

            string numberMode = state.Policy?.NumberDisplayMode;
            string missingFallback = state.Policy?.MissingValueFallback;
            string display = resolved.FormatDisplay(reference.Format, context.Culture, numberMode, missingFallback, out bool invalidFormat);
            if (invalidFormat)
            {
                state.Diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Warning,
                    "invalid-value-format",
                    $"Invalid format string '{reference.Format}' for slot '{reference.SlotId}'; fell back to default formatting."));
            }
            string role = ResolveValueRole(resolved);
            targetSpans.Add(new InlineSpan(InlineSpanKind.Value, display, role, null, resolved));
        }

        private ResolvedValue EvaluateValueRef(
            MessageSegment segment,
            IDescriptionResolveContext context,
            ResolutionState state,
            bool preserveUnresolved,
            out bool keepRawToken)
        {
            keepRawToken = false;
            var reference = segment.ValueRef;
            if (reference.IsPositional)
            {
                if (context.PositionalArguments != null &&
                    reference.PositionalIndex >= 0 &&
                    reference.PositionalIndex < context.PositionalArguments.Count)
                {
                    return WrapPositionalObject(
                        context.PositionalArguments[reference.PositionalIndex],
                        reference.Format,
                        context.Culture,
                        state.Diagnostics);
                }

                if (preserveUnresolved && !string.IsNullOrEmpty(segment.RawToken))
                {
                    keepRawToken = true;
                    return default;
                }
                state.Diagnostics.Add(new DescriptionDiagnostic(
                    DescriptionDiagnosticSeverity.Warning,
                    "missing-positional-arg",
                    $"Positional argument {{{reference.PositionalIndex}}} was not supplied."));
                return ResolvedValue.Missing();
            }

            if (context.TryGetScopedValue(reference.SlotId, out var scoped))
                return scoped;

            if (_registry.TryGetDescriptor(reference.SlotId, out var descriptor))
            {
                if (context.IsExternalModContent && !descriptor.AllowInExternalMods)
                {
                    state.Diagnostics.Add(new DescriptionDiagnostic(
                        DescriptionDiagnosticSeverity.Error,
                        "mod-disallowed-slot",
                        $"External mod template is not authorized to read slot '{reference.SlotId}'."));
                    return ResolvedValue.Error("unauthorized-slot", "?");
                }

                for (int i = 0; i < descriptor.Dependencies.Count; i++)
                    state.Dependencies.Add(descriptor.Dependencies[i]);
                try
                {
                    var rv = descriptor.Reader(context, reference);
                    if (preserveUnresolved && rv.IsUnboundContext && !string.IsNullOrEmpty(segment.RawToken))
                    {
                        keepRawToken = true;
                        return default;
                    }
                    return rv;
                }
                catch (Exception ex)
                {
                    state.Diagnostics.Add(new DescriptionDiagnostic(
                        DescriptionDiagnosticSeverity.Error,
                        "value-slot-exception",
                        $"Slot '{reference.SlotId}' reader failed: {ex.Message}"));
                    return ResolvedValue.Error(ex.Message);
                }
            }

            if (preserveUnresolved && !string.IsNullOrEmpty(segment.RawToken))
            {
                keepRawToken = true;
                return default;
            }
            state.Diagnostics.Add(new DescriptionDiagnostic(
                DescriptionDiagnosticSeverity.Warning,
                "unresolved-value-slot",
                $"Value slot '{reference.SlotId}' is not registered."));
            return ResolvedValue.Missing(null, $"Unknown slot '{reference.SlotId}'");
        }

        private static ResolvedValue WrapPositionalObject(
            object arg,
            string format,
            CultureInfo culture,
            List<DescriptionDiagnostic> diagnostics)
        {
            if (arg == null) return ResolvedValue.Missing();
            if (arg is ResolvedValue rv) return rv;
            if (arg is int iv) return ResolvedValue.KnownNumber(iv, ResolvedValueType.Int);
            if (arg is long lv) return ResolvedValue.KnownNumber(lv, ResolvedValueType.Int);
            if (arg is float fv) return ResolvedValue.KnownNumber(fv, ResolvedValueType.Float);
            if (arg is double dv) return ResolvedValue.KnownNumber(dv, ResolvedValueType.Float);
            var ci = culture ?? CultureInfo.InvariantCulture;
            if (arg is IFormattable formattable && !string.IsNullOrEmpty(format))
            {
                try
                {
                    return ResolvedValue.KnownText(formattable.ToString(format, ci));
                }
                catch (FormatException)
                {
                    diagnostics?.Add(new DescriptionDiagnostic(
                        DescriptionDiagnosticSeverity.Warning,
                        "invalid-value-format",
                        $"Invalid format string '{format}' for positional argument; fell back to default formatting."));
                    return ResolvedValue.KnownText(arg.ToString());
                }
            }
            return ResolvedValue.KnownText(arg.ToString());
        }

        private static string ResolveValueRole(ResolvedValue value)
        {
            if (value.Availability == ValueAvailability.Error) return "value.error";
            if (value.Availability == ValueAvailability.Missing) return "value.missing";
            if (value.Availability == ValueAvailability.Conditional) return "value.conditional";
            switch (value.Tone)
            {
                case ValueTone.Positive: return "value.positive";
                case ValueTone.Negative: return "value.negative";
                case ValueTone.Modified: return "value.modified";
                case ValueTone.Muted: return "value.muted";
                default: return "value.neutral";
            }
        }

        public static string FlattenSpans(IReadOnlyList<InlineSpan> spans)
        {
            if (spans == null || spans.Count == 0) return string.Empty;
            var sb = new StringBuilder();
            for (int i = 0; i < spans.Count; i++)
            {
                var span = spans[i];
                if (span.Kind == InlineSpanKind.SemanticRef && span.WrapInBrackets)
                    sb.Append('[').Append(span.Text).Append(']');
                else
                    sb.Append(span.Text);
            }
            return sb.ToString();
        }

        private static string BuildGlossaryDedupKey(SemanticRef reference) =>
            $"{reference.Namespace}:{reference.Id}";

        private sealed class ResolutionState
        {
            public ResolutionState(int maxDepth, int maxEntries, DescriptionPresentationPolicy policy = null)
            {
                MaxDepth = Math.Max(0, maxDepth);
                MaxEntries = Math.Max(0, maxEntries);
                Policy = policy;
            }

            public int MaxDepth { get; }
            public int MaxEntries { get; }
            public DescriptionPresentationPolicy Policy { get; }
            public bool HasExpandableReferences { get; set; }
            public List<GlossaryEntry> Glossary { get; } = new List<GlossaryEntry>();
            public Dictionary<string, int> ExpandedDepthByKey { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> GlossaryIndexByKey { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> ActiveStack { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<DependencyKey> Dependencies { get; } = new List<DependencyKey>();
            public List<DescriptionDiagnostic> Diagnostics { get; } = new List<DescriptionDiagnostic>();
        }
    }

    /// <summary>
    /// Shared CI &amp; runtime template validator. Compares semantic identity and value-slot contracts
    /// across locales while permitting word-order changes, repeated semantic mentions, and surface-form inflections.
    /// </summary>
    public static class DescriptionTemplateValidator
    {
        public static IReadOnlyList<DescriptionDiagnostic> ValidateEntryAcrossLocales(
            string entryId,
            string referenceTemplate,
            IReadOnlyDictionary<string, string> localizedTemplates,
            DescriptionRegistry registry,
            IDescriptionResolveContext validationContext = null,
            MessageSchema schema = null,
            bool flagEmptyTranslations = false)
        {
            var issues = new List<DescriptionDiagnostic>();
            var refSchema = CloneSchemaWithSource(schema, $"{entryId}[Reference]");
            var refPlan = DescriptionCompiler.Compile(referenceTemplate ?? string.Empty, registry, refSchema);
            issues.AddRange(refPlan.Diagnostics);

            var refSemanticIds = CollectSemanticSet(refPlan);
            var refValueCounts = CollectValueCounts(refPlan);
            var refInputHints = CollectInputHintSet(refPlan);
            ValidatePlanReferences(entryId, "Reference", refPlan, registry, validationContext, issues);

            if (localizedTemplates == null)
                return issues;

            foreach (var pair in localizedTemplates)
            {
                string locale = pair.Key ?? string.Empty;
                string text = pair.Value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(text))
                {
                    if (flagEmptyTranslations && !string.IsNullOrWhiteSpace(referenceTemplate))
                    {
                        issues.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "empty-translation",
                            $"{entryId} [{locale}] translation is empty while source is non-empty.",
                            $"{entryId}[{locale}]"));
                    }
                    continue;
                }

                var locSchema = CloneSchemaWithSource(schema, $"{entryId}[{locale}]");
                var locPlan = DescriptionCompiler.Compile(text, registry, locSchema);
                issues.AddRange(locPlan.Diagnostics);
                ValidatePlanReferences(entryId, locale, locPlan, registry, validationContext, issues);

                // Compare required value slots with exact multiplicity (catches lost duplicate {0} or value slots!).
                var locValueCounts = CollectValueCounts(locPlan);
                foreach (var kv in refValueCounts)
                {
                    locValueCounts.TryGetValue(kv.Key, out int actual);
                    if (actual < kv.Value)
                    {
                        issues.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "missing-value-slot",
                            $"{entryId} [{locale}] missing value slot '{kv.Key}' (expected >= {kv.Value}, actual {actual}).",
                            $"{entryId}[{locale}]"));
                    }
                }
                foreach (var kv in locValueCounts)
                {
                    if (!refValueCounts.ContainsKey(kv.Key))
                    {
                        issues.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "unexpected-value-slot",
                            $"{entryId} [{locale}] contains unexpected value slot '{kv.Key}'.",
                            $"{entryId}[{locale}]"));
                    }
                }

                // Compare canonical semantic identity set (permits surface-form inflections & repeated mentions).
                var locSemanticIds = CollectSemanticSet(locPlan);
                foreach (var id in refSemanticIds)
                {
                    if (!locSemanticIds.Contains(id))
                    {
                        issues.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "missing-semantic-ref",
                            $"{entryId} [{locale}] missing canonical semantic reference '{id}'.",
                            $"{entryId}[{locale}]"));
                    }
                }
                foreach (var id in locSemanticIds)
                {
                    if (!refSemanticIds.Contains(id))
                    {
                        issues.Add(new DescriptionDiagnostic(
                            DescriptionDiagnosticSeverity.Error,
                            "unexpected-semantic-ref",
                            $"{entryId} [{locale}] contains unexpected semantic reference '{id}'.",
                            $"{entryId}[{locale}]"));
                    }
                }

                var locInputHints = CollectInputHintSet(locPlan);
                foreach (var id in refInputHints) if (!locInputHints.Contains(id)) issues.Add(new DescriptionDiagnostic(DescriptionDiagnosticSeverity.Error, "missing-input-hint", $"{entryId} [{locale}] missing input hint '{{input:{id}}}'.", $"{entryId}[{locale}]"));
                foreach (var id in locInputHints) if (!refInputHints.Contains(id)) issues.Add(new DescriptionDiagnostic(DescriptionDiagnosticSeverity.Error, "unexpected-input-hint", $"{entryId} [{locale}] contains unexpected input hint '{{input:{id}}}'.", $"{entryId}[{locale}]"));
            }

            return issues;
        }

        private static void ValidatePlanReferences(
            string entryId,
            string locale,
            MessagePlan plan,
            DescriptionRegistry registry,
            IDescriptionResolveContext ctx,
            List<DescriptionDiagnostic> issues)
        {
            if (registry == null) return;
            var checkCtx = ctx ?? new DescriptionResolveContext { LocaleCode = locale };
            for (int i = 0; i < plan.SemanticRefs.Count; i++)
            {
                var r = plan.SemanticRefs[i];
                if (!registry.TryResolve(r, checkCtx, out _))
                {
                    issues.Add(new DescriptionDiagnostic(
                        DescriptionDiagnosticSeverity.Error,
                        "unknown-semantic-id",
                        $"{entryId} [{locale}] references unknown semantic id '{r.CanonicalKey}'.",
                        $"{entryId}[{locale}]"));
                }
            }
        }

        private static HashSet<string> CollectSemanticSet(MessagePlan plan)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < plan.SemanticRefs.Count; i++)
                set.Add(plan.SemanticRefs[i].CanonicalKey);
            return set;
        }

        private static HashSet<string> CollectInputHintSet(MessagePlan plan)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < plan.InputHints.Count; i++)
                if (plan.InputHints[i].IsValid)
                    set.Add(plan.InputHints[i].ActionId);
            return set;
        }

        private static Dictionary<string, int> CollectValueCounts(MessagePlan plan)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < plan.ValueRefs.Count; i++)
            {
                string key = plan.ValueRefs[i].SlotId;
                counts.TryGetValue(key, out int prev);
                counts[key] = prev + 1;
            }
            return counts;
        }

        private static MessageSchema CloneSchemaWithSource(MessageSchema source, string sourceId)
        {
            source = source ?? MessageSchema.Default;
            return new MessageSchema
            {
                SourceId = sourceId,
                RestrictNamespaces = source.RestrictNamespaces,
                AllowedNamespaces = source.AllowedNamespaces,
                RestrictValueSlots = source.RestrictValueSlots,
                AllowedValueSlots = source.AllowedValueSlots,
                AllowLegacySyntax = source.AllowLegacySyntax,
                EnforceSafeSurfaceText = source.EnforceSafeSurfaceText,
                RespectNoParseTags = source.RespectNoParseTags,
                PreserveUnresolvedTokens = source.PreserveUnresolvedTokens,
                MaxTemplateLength = source.MaxTemplateLength
            };
        }
    }
}
