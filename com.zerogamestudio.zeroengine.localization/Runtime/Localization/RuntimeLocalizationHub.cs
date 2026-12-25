using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ZeroEngine.Localization
{
    public enum LocalizationRuntimeDiagnosticKind { MissingKey = 0, FormatFailed = 1, LocaleFallbackUsed = 2 }

    public readonly struct LocalizationRuntimeDiagnostic
    {
        public LocalizationRuntimeDiagnostic(LocalizationRuntimeDiagnosticKind kind, string localeCode, LocKey key, string detail = null)
        { Kind = kind; LocaleCode = localeCode ?? ""; Key = key; Detail = detail ?? ""; }
        public LocalizationRuntimeDiagnosticKind Kind { get; }
        public string LocaleCode { get; }
        public LocKey Key { get; }
        public string Detail { get; }
    }

    /// <summary>Thin adapter exposing legacy/third-party runtime tables (e.g. Pixel Crushers TextTable) to ZeroEngine catalogs and audit gates.</summary>
    public interface ILocalizationTableAdapter { IEnumerable<ILocalizationTableSnapshot> EnumerateTables(); }

    /// <summary>Provides required <see cref="LocKey"/> contracts that Gate 4 validates across all release locales.</summary>
    public interface ILocalizationRequiredKeysProvider { IEnumerable<LocKey> GetRequiredKeys(); }

    /// <summary>Adapts any synchronous <see cref="ILocalizationCatalog"/> directly to the 2.1/2.2 async <see cref="ILocalizationProvider"/> contract.</summary>
    public sealed class CatalogLocalizationProvider : ILocalizationProvider
    {
        private readonly Func<ILocalizationCatalog> _catalog;
        public CatalogLocalizationProvider(ILocalizationCatalog catalog) : this(() => catalog ?? throw new ArgumentNullException(nameof(catalog))) { }
        public CatalogLocalizationProvider(Func<ILocalizationCatalog> catalogAccessor) { _catalog = catalogAccessor ?? throw new ArgumentNullException(nameof(catalogAccessor)); }

        public IReadOnlyList<string> AvailableLocales => _catalog()?.SupportedLocales ?? Array.Empty<string>();

        public Task<LocalizationProviderResult> InitializeAsync(CancellationToken ct) =>
            Task.FromResult(ct.IsCancellationRequested ? LocalizationProviderResult.Cancelled() : _catalog() == null ? LocalizationProviderResult.Failed("catalog-not-configured") : LocalizationProviderResult.Succeeded());

        public Task<LocalizationProviderResult> PreloadAsync(string localeCode, IReadOnlyList<string> requiredTables, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromResult(LocalizationProviderResult.Cancelled());
            var cat = _catalog();
            if (cat == null) return Task.FromResult(LocalizationProviderResult.Failed("catalog-not-configured"));
            if (requiredTables != null)
                for (int i = 0; i < requiredTables.Count; i++)
                    if (!string.IsNullOrWhiteSpace(requiredTables[i]) && !cat.TryGetTable(requiredTables[i], out _))
                        return Task.FromResult(LocalizationProviderResult.Failed($"required-table-missing:{requiredTables[i]}"));
            return Task.FromResult(LocalizationProviderResult.Succeeded());
        }

        public Task<LocalizationProviderTextResult> GetTextAsync(string localeCode, string tableName, string key, CancellationToken ct)
        {
            if (ct.IsCancellationRequested) return Task.FromResult(LocalizationProviderTextResult.Cancelled());
            var cat = _catalog();
            if (cat == null) return Task.FromResult(LocalizationProviderTextResult.Failed("catalog-not-configured"));
            return Task.FromResult(cat.TryGet(tableName, key, localeCode, out string val) && !string.IsNullOrEmpty(val) ? LocalizationProviderTextResult.Found(val) : LocalizationProviderTextResult.Missing());
        }
    }

    /// <summary>
    /// Single runtime authority for active locale, script-safe boot detection, native endonyms,
    /// unified multi-language message formatting ({0}, {plural:}, {ko:}, {fr:}), and telemetry diagnostics.
    /// </summary>
    public static class RuntimeLocalizationHub
    {
        private static LocaleRegistry _registry = LocaleRegistry.Default;
        private static ILocalizationCatalog _catalog;
        private static LocaleProfile _activeProfile = LocaleRegistry.Default.GetProfileOrDefault("en-US");
        private static string _fallbackLocale = "en-US";

        public static event Action<LocaleProfile, LocaleProfile> ActiveLocaleChanged;
        public static event Action<ILocalizationCatalog> CatalogChanged;
        public static event Action<LocalizationRuntimeDiagnostic> DiagnosticRaised;

        public static LocaleRegistry Registry => _registry;
        public static ILocalizationCatalog ActiveCatalog => _catalog;
        public static LocaleProfile ActiveProfile => _activeProfile;
        public static LocaleId ActiveLocaleId => _activeProfile?.Id ?? new LocaleId(_fallbackLocale);
        public static string ActiveLocaleCode => _activeProfile?.CanonicalCode ?? _fallbackLocale;
        public static CultureInfo ActiveCulture => _activeProfile?.Culture ?? CultureInfo.InvariantCulture;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetRuntimeState() => ResetInternal();

        public static void Configure(ILocalizationCatalog catalog, LocaleRegistry registry = null, string fallbackLocale = "en-US")
        {
            _registry = registry ?? LocaleRegistry.Default;
            _catalog = catalog;
            _fallbackLocale = LocaleId.Normalize(fallbackLocale);
            if (string.IsNullOrEmpty(_fallbackLocale)) _fallbackLocale = "en-US";
            _activeProfile ??= _registry.GetProfileOrDefault(_fallbackLocale);
            CatalogChanged?.Invoke(_catalog);
        }

        public static ILocalizationProvider CreateAsyncProvider() => new CatalogLocalizationProvider(() => _catalog);

        public static string DetectBootLocale(string savedLocaleCode, IReadOnlyList<string> supportedLocales = null, string defaultLocale = null)
        {
            var supported = supportedLocales ?? _catalog?.SupportedLocales;
            string fb = string.IsNullOrWhiteSpace(defaultLocale) ? _fallbackLocale : defaultLocale;
            if (!string.IsNullOrWhiteSpace(savedLocaleCode))
                return _registry.ResolveCanonical(savedLocaleCode, supported, fb, strictScriptSeparation: true);
            return _registry.ResolveFromSystemLanguageName(Application.systemLanguage.ToString(), supported, fb);
        }

        public static LocaleProfile SetLocale(string rawCodeOrAlias)
        {
            string resolved = _registry.ResolveCanonical(rawCodeOrAlias, _catalog?.SupportedLocales, _fallbackLocale, strictScriptSeparation: true);
            var next = _registry.GetProfileOrDefault(resolved, _fallbackLocale) ?? new LocaleProfile(resolved, resolved, resolved, null);

            if (!string.IsNullOrWhiteSpace(rawCodeOrAlias))
            {
                var req = new LocaleId(rawCodeOrAlias);
                if (req.IsValid && !req.Equals(next.Id) && !req.IsScriptCompatibleWith(next.Id))
                    RaiseDiagnostic(new LocalizationRuntimeDiagnostic(LocalizationRuntimeDiagnosticKind.LocaleFallbackUsed, next.CanonicalCode, default, $"Requested '{rawCodeOrAlias}' resolved to '{next.CanonicalCode}'."));
            }

            var prev = _activeProfile;
            if (prev != null && prev.Id.Equals(next.Id)) return next;
            _activeProfile = next;
            if (ActiveLocaleChanged != null)
                foreach (var d in ActiveLocaleChanged.GetInvocationList())
                    try { ((Action<LocaleProfile, LocaleProfile>)d)(prev, next); } catch (Exception ex) { Debug.LogException(ex); }
            return next;
        }

        public static string GetNativeLanguageName(string localeCodeOrAlias) => _registry.GetNativeName(localeCodeOrAlias);

        public static bool TryGet(LocKey key, out string text) { text = null; return key.IsValid && _catalog != null && _catalog.TryGet(key.TableId, key.EntryKey, ActiveLocaleCode, out text); }
        public static bool TryGet(string tableId, string entryKey, out string text) => TryGet(new LocKey(tableId, entryKey), out text);

        public static string GetOrFallback(LocKey key, string fallback = null)
        {
            if (TryGet(key, out string text) && !string.IsNullOrEmpty(text)) return text;
            RaiseDiagnostic(new LocalizationRuntimeDiagnostic(LocalizationRuntimeDiagnosticKind.MissingKey, ActiveLocaleCode, key, "Key not found or empty."));
            return fallback ?? MissingKeyFormatter.Format(key.EntryKey);
        }
        public static string GetOrFallback(string tableId, string entryKey, string fallback = null) => GetOrFallback(new LocKey(tableId, entryKey), fallback);

        public static bool TryGetFormatted(LocKey key, out string formatted, params object[] args)
        {
            formatted = null;
            if (!TryGet(key, out string template) || string.IsNullOrEmpty(template)) return false;
            if (LocalizationMessageFormatter.TryFormat(template, ActiveLocaleCode, out formatted, out string err, args)) return true;
            RaiseDiagnostic(new LocalizationRuntimeDiagnostic(LocalizationRuntimeDiagnosticKind.FormatFailed, ActiveLocaleCode, key, err));
            return false;
        }

        public static string GetFormattedOrFallback(LocKey key, params object[] args)
        {
            if (TryGetFormatted(key, out string formatted, args)) return formatted;
            if (!TryGet(key, out string raw) || string.IsNullOrEmpty(raw))
            {
                RaiseDiagnostic(new LocalizationRuntimeDiagnostic(LocalizationRuntimeDiagnosticKind.MissingKey, ActiveLocaleCode, key, "Key not found or empty for formatted lookup."));
                return MissingKeyFormatter.Format(key.EntryKey);
            }
            return raw;
        }
        public static string GetFormattedOrFallback(string tableId, string entryKey, params object[] args) => GetFormattedOrFallback(new LocKey(tableId, entryKey), args);

#if UNITY_INCLUDE_TESTS
        public static void ResetForTests() => ResetInternal();
#endif

        private static void ResetInternal()
        {
            _registry = LocaleRegistry.Default; _catalog = null; _fallbackLocale = "en-US";
            _activeProfile = _registry.GetProfileOrDefault("en-US");
            ActiveLocaleChanged = null; CatalogChanged = null; DiagnosticRaised = null;
        }

        private static void RaiseDiagnostic(LocalizationRuntimeDiagnostic diag)
        {
            if (DiagnosticRaised == null) return;
            foreach (var d in DiagnosticRaised.GetInvocationList())
                try { ((Action<LocalizationRuntimeDiagnostic>)d)(diag); } catch { }
        }
    }
}
