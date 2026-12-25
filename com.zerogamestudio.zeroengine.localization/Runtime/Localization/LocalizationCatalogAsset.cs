using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Localization
{
    /// <summary>Project runtime catalog aggregating native <see cref="LocalizationTableAsset"/>s and optional external/overlay layers.</summary>
    [CreateAssetMenu(fileName = "LocalizationCatalog", menuName = "ZeroEngine/Localization/Localization Catalog Asset")]
    public sealed class LocalizationCatalogAsset : ScriptableObject, ILocalizationCatalog
    {
        [SerializeField] private string _referenceLocale = "zh-CN";
        [SerializeField] private string[] _supportedLocales = { "zh-CN", "zh-TW", "en-US", "ja-JP", "ko-KR", "fr-FR", "de-DE", "es-ES", "ru-RU", "pt-BR", "it-IT", "nl-NL", "pl-PL" };
        [SerializeField] private LocalizationTableAsset[] _tables = Array.Empty<LocalizationTableAsset>();

        [NonSerialized] private Dictionary<string, ILocalizationTableSnapshot> _lookup;
        [NonSerialized] private List<string> _ids;
        [NonSerialized] private readonly Dictionary<string, ILocalizationTableSnapshot> _external = new Dictionary<string, ILocalizationTableSnapshot>(StringComparer.OrdinalIgnoreCase);

        public string ReferenceLocale => LocaleId.Normalize(_referenceLocale);
        public IReadOnlyList<string> SupportedLocales => _supportedLocales ?? Array.Empty<string>();
        public IReadOnlyList<string> TableIds { get { EnsureLookup(); return _ids; } }
        public IReadOnlyList<LocalizationTableAsset> TableAssets => _tables ?? Array.Empty<LocalizationTableAsset>();

        private void OnEnable() => Invalidate();
        private void Invalidate() { _lookup = null; _ids = null; }

        public void Configure(string referenceLocale, string[] supportedLocales, LocalizationTableAsset[] tables)
        { _referenceLocale = LocaleId.Normalize(referenceLocale); _supportedLocales = supportedLocales ?? Array.Empty<string>(); _tables = tables ?? Array.Empty<LocalizationTableAsset>(); Invalidate(); }

        public void RegisterExternalTable(ILocalizationTableSnapshot snapshot)
        { if (snapshot == null || string.IsNullOrWhiteSpace(snapshot.TableId)) return; _external[snapshot.TableId.Trim()] = snapshot; Invalidate(); }

        public void ClearExternalTables() { _external.Clear(); Invalidate(); }

        /// <summary>Creates a layered <see cref="CompositeLocalizationCatalog"/> placing <paramref name="higherPriorityOverlays"/> above this base catalog.</summary>
        public CompositeLocalizationCatalog WithOverlays(params ILocalizationCatalog[] higherPriorityOverlays)
        {
            var layers = new List<ILocalizationCatalog>((higherPriorityOverlays?.Length ?? 0) + 1);
            if (higherPriorityOverlays != null) layers.AddRange(higherPriorityOverlays);
            layers.Add(this);
            return new CompositeLocalizationCatalog(layers, ReferenceLocale);
        }

        public bool TryGetTable(string tableId, out ILocalizationTableSnapshot table) { table = null; return !string.IsNullOrWhiteSpace(tableId) && EnsureLookup().TryGetValue(tableId.Trim(), out table); }
        public bool TryGetExact(string tableId, string key, string localeCode, out string text) { text = null; return TryGetTable(tableId, out var t) && t.TryGetExact(key, localeCode, out text); }
        public bool TryGet(string tableId, string key, string localeCode, out string text) { text = null; return TryGetTable(tableId, out var t) && t.TryGet(key, localeCode, out text); }

        private Dictionary<string, ILocalizationTableSnapshot> EnsureLookup()
        {
            if (_lookup != null) return _lookup;
            _lookup = new Dictionary<string, ILocalizationTableSnapshot>(StringComparer.OrdinalIgnoreCase);
            _ids = new List<string>();
            if (_tables != null)
                for (int i = 0; i < _tables.Length; i++)
                    if (_tables[i] != null && !string.IsNullOrWhiteSpace(_tables[i].TableId))
                    { if (!_lookup.ContainsKey(_tables[i].TableId)) _ids.Add(_tables[i].TableId); _lookup[_tables[i].TableId] = _tables[i]; }
            foreach (var p in _external) { if (!_lookup.ContainsKey(p.Key)) _ids.Add(p.Key); _lookup[p.Key] = p.Value; }
            return _lookup;
        }
    }
}
