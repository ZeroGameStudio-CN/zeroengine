using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Localization
{
    [Serializable]
    public struct LocalizedLocaleValue
    {
        [SerializeField] private string _locale;
        [SerializeField] private string _value;
        public LocalizedLocaleValue(string locale, string value) { _locale = locale ?? ""; _value = value ?? ""; }
        public string Locale => _locale;
        public string Value => _value;
    }

    [Serializable]
    public struct LocalizedTableEntryData
    {
        [SerializeField] private string _key;
        [SerializeField] private string _notes;
        [SerializeField] private LocalizedLocaleValue[] _values;
        public LocalizedTableEntryData(string key, LocalizedLocaleValue[] values, string notes = null) { _key = key ?? ""; _notes = notes ?? ""; _values = values ?? Array.Empty<LocalizedLocaleValue>(); }
        public string Key => _key;
        public string Notes => _notes;
        public LocalizedLocaleValue[] Values => _values ?? Array.Empty<LocalizedLocaleValue>();
    }

    /// <summary>Native read-only runtime localization table compiled one-way from canonical CSV/JSON source.</summary>
    [CreateAssetMenu(fileName = "LocalizationTable", menuName = "ZeroEngine/Localization/Localization Table Asset")]
    public sealed class LocalizationTableAsset : ScriptableObject, ILocalizationTableSnapshot
    {
        [SerializeField] private string _tableId = string.Empty;
        [SerializeField] private string _fallbackLocale = "en-US";
        [SerializeField] private string[] _locales = Array.Empty<string>();
        [SerializeField] private LocalizedTableEntryData[] _entries = Array.Empty<LocalizedTableEntryData>();
        [SerializeField] private string _sourceHash = string.Empty;

        [NonSerialized] private InMemoryLocalizationTable _index;

        public string TableId => string.IsNullOrWhiteSpace(_tableId) ? name : _tableId.Trim();
        public string FallbackLocale => _fallbackLocale;
        public string SourceHash => _sourceHash;
        public IReadOnlyList<string> Locales => EnsureIndex().Locales;
        public IReadOnlyList<string> Keys => EnsureIndex().Keys;

        private void OnEnable() => _index = null;
        public bool TryGetExact(string key, string localeCode, out string text) => EnsureIndex().TryGetExact(key, localeCode, out text);
        public bool TryGet(string key, string localeCode, out string text) => EnsureIndex().TryGet(key, localeCode, out text);

        public void ReplaceFromSnapshot(string tableId, ILocalizationTableSnapshot snapshot, string fallbackLocale = "en-US", string sourceHash = null)
        {
            _tableId = (tableId ?? snapshot?.TableId ?? name ?? "").Trim();
            _fallbackLocale = LocaleId.Normalize(fallbackLocale);
            _sourceHash = sourceHash ?? "";
            _index = null;

            if (snapshot == null) { _locales = Array.Empty<string>(); _entries = Array.Empty<LocalizedTableEntryData>(); return; }
            _locales = new string[snapshot.Locales.Count];
            for (int i = 0; i < _locales.Length; i++) _locales[i] = LocaleId.Normalize(snapshot.Locales[i]);

            _entries = new LocalizedTableEntryData[snapshot.Keys.Count];
            for (int k = 0; k < _entries.Length; k++)
            {
                string key = snapshot.Keys[k];
                var vals = new List<LocalizedLocaleValue>(_locales.Length);
                for (int l = 0; l < _locales.Length; l++)
                    if (snapshot.TryGetExact(key, _locales[l], out string v)) vals.Add(new LocalizedLocaleValue(_locales[l], v));
                _entries[k] = new LocalizedTableEntryData(key, vals.ToArray());
            }
        }

        private static readonly Func<LocalizedLocaleValue[], int, KeyValuePair<string, string>> ValuePairSelector =
            (values, index) => new KeyValuePair<string, string>(values[index].Locale, values[index].Value);

        private InMemoryLocalizationTable EnsureIndex()
        {
            if (_index != null) return _index;
            var recs = new List<LocalizationEntryRecord>(_entries?.Length ?? 0);
            if (_entries != null)
            {
                for (int i = 0; i < _entries.Length; i++)
                {
                    var e = _entries[i];
                    if (string.IsNullOrEmpty(e.Key)) continue;
                    var values = e.Values;
                    recs.Add(LocalizationEntryRecord.Create(e.Key, values.Length, values, ValuePairSelector, e.Notes));
                }
            }
            return _index = new InMemoryLocalizationTable(TableId, _locales, recs, _fallbackLocale);
        }
    }
}
