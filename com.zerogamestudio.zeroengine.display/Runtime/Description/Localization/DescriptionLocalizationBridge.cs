using System;
using System.Collections.Generic;
using ZeroEngine.Localization;

namespace ZeroEngine.Description.Localization
{
    /// <summary>Single-source bridge binding Description grammar directly to ZeroEngine.Localization.Core.</summary>
    public static class DescriptionLocalizationRuntimeBridge
    {
        private sealed class CoreLinguisticProvider : IDescriptionLinguisticProvider
        {
            public string EvaluateKoreanParticle(string precedingText, string spec) => KoreanGrammar.SelectParticle(precedingText, spec);
            public string EvaluateFrenchElision(string followingText, string spec) => FrenchGrammar.SelectElision(followingText, spec);
            public string GetCldrPluralCategoryName(string localeCode, double value) => CldrPluralRules.GetCardinalCategory(localeCode, value).ToString().ToLowerInvariant();
        }

        private static readonly CoreLinguisticProvider Provider = new CoreLinguisticProvider();
        public static void EnsureSingleSourceLinguistics() => DescriptionGrammarEvaluator.ExternalProvider = Provider;
    }

    /// <summary>Adapts any <see cref="ILocalizationCatalog"/> directly to <see cref="ITemplateSource"/>.</summary>
    public sealed class LocalizationCatalogTemplateSource : ITemplateSource
    {
        private readonly Func<ILocalizationCatalog> _catalog;
        private readonly bool _exactOnly;

        public LocalizationCatalogTemplateSource(ILocalizationCatalog catalog, bool exactLocaleOnly = false)
            : this(() => catalog ?? throw new ArgumentNullException(nameof(catalog)), exactLocaleOnly) { }

        public LocalizationCatalogTemplateSource(Func<ILocalizationCatalog> catalogAccessor, bool exactLocaleOnly = false)
        {
            _catalog = catalogAccessor ?? throw new ArgumentNullException(nameof(catalogAccessor));
            _exactOnly = exactLocaleOnly;
            DescriptionLocalizationRuntimeBridge.EnsureSingleSourceLinguistics();
        }

        public bool TryGetTemplate(string tableId, string entryKey, string localeCode, out string template)
        {
            template = null;
            var cat = _catalog();
            if (cat == null) return false;
            return _exactOnly ? cat.TryGetExact(tableId, entryKey, localeCode, out template) : cat.TryGet(tableId, entryKey, localeCode, out template);
        }
    }

    /// <summary>Creates <see cref="DescriptionResolveContext"/> with LocaleCode and Culture auto-populated from <see cref="LocaleRegistry"/>.</summary>
    public static class DescriptionLocalizationContextFactory
    {
        public static DescriptionResolveContext Create(string localeCodeOrAlias, ProjectionMode mode = ProjectionMode.Definition, LocaleRegistry registry = null, string fallbackLocale = "en-US", IInputHintResolver inputHintResolver = null)
        {
            DescriptionLocalizationRuntimeBridge.EnsureSingleSourceLinguistics();
            var prof = (registry ?? LocaleRegistry.Default).GetProfileOrDefault(localeCodeOrAlias, fallbackLocale);
            return Create(prof, mode, inputHintResolver, localeCodeOrAlias);
        }

        public static DescriptionResolveContext Create(LocaleProfile profile, ProjectionMode mode = ProjectionMode.Definition, IInputHintResolver inputHintResolver = null, string rawFallback = "en-US")
        {
            DescriptionLocalizationRuntimeBridge.EnsureSingleSourceLinguistics();
            var ctx = new DescriptionResolveContext
            {
                LocaleCode = profile?.CanonicalCode ?? LocaleId.Normalize(rawFallback),
                Mode = mode,
                Culture = profile?.Culture ?? DescriptionLabelCatalog.ResolveCulture(rawFallback)
            };
            if (inputHintResolver != null) ctx.SetObject("input.resolver", inputHintResolver);
            return ctx;
        }
    }

    /// <summary>Bridges <see cref="DescriptionTemplateValidator"/> into Gate 6 (<see cref="LocalizationAuditGateId.PlaceholderAndSemantic"/>).</summary>
    public sealed class DescriptionLocalizationEntryValidator : ILocalizationEntryValidator
    {
        private readonly DescriptionRegistry _registry;
        private readonly MessageSchema _schema;
        private readonly Func<string, LocalizationTableRole, bool> _tableFilter;
        private readonly bool _flagEmpty;

        public DescriptionLocalizationEntryValidator(DescriptionRegistry registry = null, MessageSchema schema = null, Func<string, LocalizationTableRole, bool> tableFilter = null, bool flagEmptyTranslations = false)
        {
            _registry = registry;
            _schema = schema ?? MessageSchema.Default;
            _tableFilter = tableFilter;
            _flagEmpty = flagEmptyTranslations;
        }

        public void ValidateEntry(string tableId, string entryKey, LocalizationTableRole role, string referenceLocale, string referenceText, IReadOnlyDictionary<string, string> translationsByLocale, ICollection<LocalizationAuditFinding> findings)
        {
            if (findings == null || string.IsNullOrWhiteSpace(referenceText)) return;
            if (_tableFilter != null && !_tableFilter(tableId, role)) return;

            var ctx = DescriptionLocalizationContextFactory.Create(referenceLocale);
            var diags = DescriptionTemplateValidator.ValidateEntryAcrossLocales($"{tableId}/{entryKey}", referenceText, translationsByLocale, _registry, ctx, _schema, _flagEmpty);
            for (int i = 0; i < diags.Count; i++)
            {
                var d = diags[i];
                var sev = d.Severity == DescriptionDiagnosticSeverity.Error ? LocalizationAuditSeverity.Error : (d.Severity == DescriptionDiagnosticSeverity.Warning ? LocalizationAuditSeverity.Warning : LocalizationAuditSeverity.Info);
                int open = string.IsNullOrEmpty(d.Source) ? -1 : d.Source.LastIndexOf('[');
                int close = open >= 0 ? d.Source.LastIndexOf(']') : -1;
                string loc = open >= 0 && close > open + 1 ? d.Source.Substring(open + 1, close - open - 1) : "";
                findings.Add(new LocalizationAuditFinding(sev, LocalizationAuditGateId.PlaceholderAndSemantic, d.Code, tableId, entryKey, loc, d.Message));
            }
        }
    }

    /// <summary>Exposes <see cref="LocalizationGlossary"/> directly to <see cref="DescriptionEngine"/> as the <c>{term:&lt;ConceptId&gt;}</c> namespace.</summary>
    public sealed class GlossarySemanticNamespaceHandler : ISemanticNamespaceHandler
    {
        private readonly Func<LocalizationGlossary> _glossary;
        private readonly string _fallbackLocale;
        private readonly bool _wrapInBrackets;
        private readonly Func<GlossaryTermEntry, IDescriptionResolveContext, string> _defProvider;

        public GlossarySemanticNamespaceHandler(LocalizationGlossary glossary, string @namespace = "term", string fallbackLocale = "en-US", bool wrapInBrackets = true, Func<GlossaryTermEntry, IDescriptionResolveContext, string> definitionProvider = null)
            : this(() => glossary ?? throw new ArgumentNullException(nameof(glossary)), @namespace, fallbackLocale, wrapInBrackets, definitionProvider) { }

        public GlossarySemanticNamespaceHandler(Func<LocalizationGlossary> glossaryAccessor, string @namespace = "term", string fallbackLocale = "en-US", bool wrapInBrackets = true, Func<GlossaryTermEntry, IDescriptionResolveContext, string> definitionProvider = null)
        {
            _glossary = glossaryAccessor ?? throw new ArgumentNullException(nameof(glossaryAccessor));
            Namespace = string.IsNullOrWhiteSpace(@namespace) ? "term" : @namespace.Trim();
            _fallbackLocale = LocaleId.Normalize(fallbackLocale);
            _wrapInBrackets = wrapInBrackets;
            _defProvider = definitionProvider;
        }

        public string Namespace { get; }

        public bool TryResolve(SemanticRef reference, IDescriptionResolveContext context, out SemanticReferenceResolution resolution)
        {
            var g = _glossary();
            if (g == null || !g.TryGet(reference.Id, out var entry)) { resolution = null; return false; }
            string loc = LocaleId.Normalize(context?.LocaleCode);
            if (!entry.TryGetCanonical(loc, out string name) && !entry.TryGetCanonical(_fallbackLocale, out name)) name = entry.ConceptId;
            string role = string.IsNullOrEmpty(entry.Domain) ? "semantic.term" : "semantic.term." + entry.Domain.ToLowerInvariant();
            string def = _defProvider?.Invoke(entry, context);
            resolution = new SemanticReferenceResolution(reference, name, role, def, expandInGlossary: !string.IsNullOrWhiteSpace(def), expandNestedRefs: true, wrapInBrackets: _wrapInBrackets, badgeText: entry.Domain);
            return true;
        }
    }

    /// <summary>Exports all 14 <see cref="DescriptionLabelKeys"/> into Gate 4 (<see cref="LocalizationAuditGateId.RequiredKeyContract"/>).</summary>
    public static class DescriptionRequiredKeysContract
    {
        public static LocKey[] GetRequiredKeys(string hostTableId = DescriptionLabelKeys.DefaultHostTableId)
        {
            string t = string.IsNullOrWhiteSpace(hostTableId) ? DescriptionLabelKeys.DefaultHostTableId : hostTableId.Trim();
            var keys = new LocKey[DescriptionLabelKeys.AllRequiredKeys.Length];
            for (int i = 0; i < keys.Length; i++) keys[i] = new LocKey(t, DescriptionLabelKeys.AllRequiredKeys[i]);
            return keys;
        }
    }
}
