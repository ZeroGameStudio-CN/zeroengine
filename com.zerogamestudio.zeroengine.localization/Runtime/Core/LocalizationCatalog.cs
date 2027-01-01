using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ZeroEngine.Localization
{
    public readonly struct LocKey : IEquatable<LocKey>
    {
        public LocKey(string tableId, string entryKey) { TableId = (tableId ?? "").Trim(); EntryKey = (entryKey ?? "").Trim(); }
        public string TableId { get; }
        public string EntryKey { get; }
        public bool IsValid => !string.IsNullOrEmpty(TableId) && !string.IsNullOrEmpty(EntryKey);
        public string CanonicalId => IsValid ? TableId + "/" + EntryKey : "";
        public static bool TryParse(string id, out LocKey key)
        {
            key = default; int s = string.IsNullOrWhiteSpace(id) ? -1 : id.IndexOf('/');
            if (s <= 0 || s >= id.Length - 1) return false;
            key = new LocKey(id.Substring(0, s), id.Substring(s + 1)); return key.IsValid;
        }
        public bool Equals(LocKey o) => string.Equals(TableId, o.TableId, StringComparison.Ordinal) && string.Equals(EntryKey, o.EntryKey, StringComparison.Ordinal);
        public override bool Equals(object o) => o is LocKey k && Equals(k);
        public override int GetHashCode() => unchecked((StringComparer.Ordinal.GetHashCode(TableId ?? "") * 397) ^ StringComparer.Ordinal.GetHashCode(EntryKey ?? ""));
        public override string ToString() => CanonicalId;
        public static bool operator ==(LocKey a, LocKey b) => a.Equals(b);
        public static bool operator !=(LocKey a, LocKey b) => !a.Equals(b);
    }

    public sealed class LocalizationEntryRecord
    {
        private readonly Dictionary<string, string> _values;
        public LocalizationEntryRecord(string key, IReadOnlyDictionary<string, string> valuesByLocale, string notes = null)
        {
            Key = (key ?? "").Trim(); Notes = notes ?? "";
            _values = new Dictionary<string, string>(valuesByLocale != null ? valuesByLocale.Count : 0, StringComparer.OrdinalIgnoreCase);
            if (valuesByLocale != null) foreach (var p in valuesByLocale) { string l = LocaleId.Normalize(p.Key); if (l.Length > 0) _values[l] = p.Value ?? ""; }
        }
        private LocalizationEntryRecord(string key, Dictionary<string, string> ownedValues, string notes)
        {
            Key = key; Notes = notes; _values = ownedValues;
        }
        public static LocalizationEntryRecord Create<TState>(string key, int valueCount, TState state, Func<TState, int, KeyValuePair<string, string>> valueAt, string notes = null)
        {
            int count = valueCount > 0 && valueAt != null ? valueCount : 0;
            var values = new Dictionary<string, string>(count, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < count; i++)
            {
                var pair = valueAt(state, i);
                string l = LocaleId.Normalize(pair.Key);
                if (l.Length > 0) values[l] = pair.Value ?? "";
            }
            return new LocalizationEntryRecord((key ?? "").Trim(), values, notes ?? "");
        }
        public string Key { get; }
        public string Notes { get; }
        public IReadOnlyDictionary<string, string> ValuesByLocale => _values;
        internal Dictionary<string, string> InternalValues => _values;
        public bool TryGetExact(string locale, out string value)
        {
            value = null;
            if (string.IsNullOrEmpty(locale)) return false;
            if (_values.TryGetValue(locale, out value)) return true;
            string l = LocaleId.Normalize(locale);
            return l.Length > 0 && _values.TryGetValue(l, out value);
        }
    }

    public readonly struct DuplicateKeyRecord
    {
        public DuplicateKeyRecord(string key, int firstRowIndex, int duplicateRowIndex) { Key = key ?? ""; FirstRowIndex = firstRowIndex; DuplicateRowIndex = duplicateRowIndex; }
        public string Key { get; }
        public int FirstRowIndex { get; }
        public int DuplicateRowIndex { get; }
    }

    public interface ILocalizationDuplicateKeyProvider { IReadOnlyList<DuplicateKeyRecord> DuplicateKeys { get; } }
    public interface ILocalizationTableSnapshot { string TableId { get; } IReadOnlyList<string> Locales { get; } IReadOnlyList<string> Keys { get; } bool TryGetExact(string key, string localeCode, out string text); bool TryGet(string key, string localeCode, out string text); }
    public interface ILocalizationCatalog { IReadOnlyList<string> TableIds { get; } IReadOnlyList<string> SupportedLocales { get; } string ReferenceLocale { get; } bool TryGetTable(string tableId, out ILocalizationTableSnapshot table); bool TryGetExact(string tableId, string key, string localeCode, out string text); bool TryGet(string tableId, string key, string localeCode, out string text); }

    public sealed class InMemoryLocalizationTable : ILocalizationTableSnapshot, ILocalizationDuplicateKeyProvider
    {
        private readonly Dictionary<string, LocalizationEntryRecord> _entries;
        private readonly string _fallback;
        private readonly LocaleRegistry _reg;

        public InMemoryLocalizationTable(string tableId, IEnumerable<string> locales, IEnumerable<LocalizationEntryRecord> entries, string fallbackLocale = "en-US", LocaleRegistry registry = null, IReadOnlyList<DuplicateKeyRecord> duplicateKeys = null)
        {
            TableId = (tableId ?? "").Trim(); _fallback = LocaleId.Normalize(fallbackLocale); _reg = registry ?? LocaleRegistry.Default;
            int capacity = entries is ICollection<LocalizationEntryRecord> col ? col.Count
                : entries is IReadOnlyCollection<LocalizationEntryRecord> rcol ? rcol.Count
                : 0;
            _entries = capacity > 0
                ? new Dictionary<string, LocalizationEntryRecord>(capacity, StringComparer.Ordinal)
                : new Dictionary<string, LocalizationEntryRecord>(StringComparer.Ordinal);
            var locList = new List<string>(); var locSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (locales != null) foreach (var l in locales) { string n = LocaleId.Normalize(l); if (n.Length > 0 && locSet.Add(n)) locList.Add(n); }
            var keyList = capacity > 0 ? new List<string>(capacity) : new List<string>();
            var dupes = new List<DuplicateKeyRecord>();
            var firstRow = capacity > 0 ? new Dictionary<string, int>(capacity, StringComparer.Ordinal) : new Dictionary<string, int>(StringComparer.Ordinal);
            int seq = 0;
            if (entries != null)
                foreach (var e in entries)
                {
                    seq++; if (e == null || string.IsNullOrEmpty(e.Key)) continue;
                    if (!firstRow.TryGetValue(e.Key, out int first)) { firstRow[e.Key] = seq; keyList.Add(e.Key); }
                    else if (duplicateKeys == null) dupes.Add(new DuplicateKeyRecord(e.Key, first, seq));
                    _entries[e.Key] = e;
                    foreach (var p in e.InternalValues) if (locSet.Add(p.Key)) locList.Add(p.Key);
                }
            Locales = locList.ToArray(); Keys = keyList.ToArray();
            DuplicateKeys = duplicateKeys != null ? duplicateKeys.ToArray() : dupes.ToArray();
        }

        public string TableId { get; }
        public IReadOnlyList<string> Locales { get; }
        public IReadOnlyList<string> Keys { get; }
        public IReadOnlyList<DuplicateKeyRecord> DuplicateKeys { get; }
        public bool TryGetRecord(string key, out LocalizationEntryRecord record) => _entries.TryGetValue(key ?? "", out record);
        public bool TryGetExact(string key, string locale, out string text) { text = null; return !string.IsNullOrEmpty(key) && _entries.TryGetValue(key, out var r) && r.TryGetExact(locale, out text); }
        public bool TryGet(string key, string locale, out string text)
        {
            text = null; if (string.IsNullOrEmpty(key) || !_entries.TryGetValue(key, out var r)) return false;
            if (r.TryGetExact(locale, out string d) && !string.IsNullOrEmpty(d)) { text = d; return true; }
            string res = _reg.ResolveCanonical(locale, Locales, _fallback, strictScriptSeparation: true);
            if (!string.IsNullOrEmpty(res) && r.TryGetExact(res, out string rv) && !string.IsNullOrEmpty(rv)) { text = rv; return true; }
            return !string.IsNullOrEmpty(_fallback) && r.TryGetExact(_fallback, out text) && !string.IsNullOrEmpty(text);
        }
    }

    public sealed class InMemoryLocalizationCatalog : ILocalizationCatalog
    {
        private readonly Dictionary<string, ILocalizationTableSnapshot> _tables = new Dictionary<string, ILocalizationTableSnapshot>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _ids = new List<string>();
        public InMemoryLocalizationCatalog(IEnumerable<ILocalizationTableSnapshot> tables, IEnumerable<string> supportedLocales = null, string referenceLocale = "zh-CN")
        {
            ReferenceLocale = LocaleId.Normalize(referenceLocale);
            var locs = new List<string>(); var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (supportedLocales != null) foreach (var l in supportedLocales) { string n = LocaleId.Normalize(l); if (n.Length > 0 && set.Add(n)) locs.Add(n); }
            if (tables != null)
                foreach (var t in tables)
                {
                    if (t == null || string.IsNullOrEmpty(t.TableId)) continue;
                    if (!_tables.ContainsKey(t.TableId)) _ids.Add(t.TableId);
                    _tables[t.TableId] = t;
                    if (supportedLocales == null && t.Locales != null) foreach (var l in t.Locales) { string n = LocaleId.Normalize(l); if (n.Length > 0 && set.Add(n)) locs.Add(n); }
                }
            SupportedLocales = locs.ToArray();
        }
        public IReadOnlyList<string> TableIds => _ids;
        public IReadOnlyList<string> SupportedLocales { get; }
        public string ReferenceLocale { get; }
        public bool TryGetTable(string tableId, out ILocalizationTableSnapshot table) => _tables.TryGetValue(tableId ?? "", out table);
        public bool TryGetExact(string tableId, string key, string locale, out string text) { text = null; return TryGetTable(tableId, out var t) && t.TryGetExact(key, locale, out text); }
        public bool TryGet(string tableId, string key, string locale, out string text) { text = null; return TryGetTable(tableId, out var t) && t.TryGet(key, locale, out text); }
    }

    /// <summary>Layered multi-source catalog (Hotfix -> Mod -> DLC -> Base, or Legacy + Native gradual migration).</summary>
    public sealed class CompositeLocalizationCatalog : ILocalizationCatalog
    {
        private readonly List<ILocalizationCatalog> _layers;
        public CompositeLocalizationCatalog(IEnumerable<ILocalizationCatalog> layersInPriorityOrder, string referenceLocale = null)
        {
            _layers = (layersInPriorityOrder ?? Array.Empty<ILocalizationCatalog>()).Where(l => l != null).ToList();
            TableIds = _layers.SelectMany(l => l.TableIds).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            SupportedLocales = _layers.SelectMany(l => l.SupportedLocales).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            ReferenceLocale = LocaleId.Normalize(string.IsNullOrEmpty(referenceLocale) ? (_layers.FirstOrDefault(l => !string.IsNullOrEmpty(l.ReferenceLocale))?.ReferenceLocale ?? "zh-CN") : referenceLocale);
        }
        public IReadOnlyList<string> TableIds { get; }
        public IReadOnlyList<string> SupportedLocales { get; }
        public string ReferenceLocale { get; }
        public bool TryGetTable(string tableId, out ILocalizationTableSnapshot table)
        {
            var matched = new List<ILocalizationTableSnapshot>();
            foreach (var l in _layers) if (l.TryGetTable(tableId, out var t) && t != null) matched.Add(t);
            table = matched.Count == 0 ? null : matched.Count == 1 ? matched[0] : new LayeredTable(tableId, matched);
            return table != null;
        }
        public bool TryGetExact(string tid, string key, string loc, out string text) { foreach (var l in _layers) if (l.TryGetExact(tid, key, loc, out text)) return true; text = null; return false; }
        public bool TryGet(string tid, string key, string loc, out string text) { foreach (var l in _layers) if (l.TryGet(tid, key, loc, out text) && !string.IsNullOrEmpty(text)) return true; text = null; return false; }

        private sealed class LayeredTable : ILocalizationTableSnapshot
        {
            private readonly List<ILocalizationTableSnapshot> _layers;
            public LayeredTable(string id, List<ILocalizationTableSnapshot> layers)
            { TableId = id; _layers = layers; Keys = layers.SelectMany(l => l.Keys).Distinct(StringComparer.Ordinal).ToArray(); Locales = layers.SelectMany(l => l.Locales).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(); }
            public string TableId { get; }
            public IReadOnlyList<string> Locales { get; }
            public IReadOnlyList<string> Keys { get; }
            public bool TryGetExact(string k, string l, out string t) { foreach (var s in _layers) if (s.TryGetExact(k, l, out t)) return true; t = null; return false; }
            public bool TryGet(string k, string l, out string t) { foreach (var s in _layers) if (s.TryGet(k, l, out t) && !string.IsNullOrEmpty(t)) return true; t = null; return false; }
        }
    }

    /// <summary>Strict RFC-4180 CSV codec preserving real newlines, literal \n visibility, and duplicate-key line numbers.</summary>
    public static class LocalizationCsvCodec
    {
        private static readonly char[] CsvQuoteChars = { ',', '"', '\r', '\n' };

        public static List<string[]> ParseRows(string csv)
        {
            var rows = new List<string[]>(); if (string.IsNullOrEmpty(csv)) return rows;
            int i = csv[0] == '\uFEFF' ? 1 : 0;
            var row = new List<string>(); var cell = new StringBuilder(); bool inQ = false, has = false;
            while (i < csv.Length)
            {
                char c = csv[i++];
                if (inQ) { if (c == '"') { if (i < csv.Length && csv[i] == '"') { cell.Append('"'); i++; } else inQ = false; } else cell.Append(c); continue; }
                if (c == '"' && cell.Length == 0 && !has) { inQ = true; has = true; }
                else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); has = false; }
                else if (c is '\r' or '\n') { if (c == '\r' && i < csv.Length && csv[i] == '\n') i++; if (has || cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); row.Clear(); cell.Clear(); has = false; } }
                else { cell.Append(c); has = true; }
            }
            if (has || cell.Length > 0 || row.Count > 0) { row.Add(cell.ToString()); rows.Add(row.ToArray()); }
            return rows;
        }

        public static string SerializeRows(IReadOnlyList<IReadOnlyList<string>> rows)
        {
            if (rows == null || rows.Count == 0) return "";
            var sb = new StringBuilder(rows.Count * 64);
            for (int r = 0; r < rows.Count; r++)
            {
                if (r > 0) sb.Append('\n');
                var row = rows[r]; if (row == null) continue;
                for (int c = 0; c < row.Count; c++)
                {
                    if (c > 0) sb.Append(',');
                    string v = row[c] ?? "";
                    if (v.IndexOfAny(CsvQuoteChars) < 0) sb.Append(v);
                    else sb.Append('"').Append(v.Replace("\"", "\"\"")).Append('"');
                }
            }
            return sb.ToString();
        }

        public static InMemoryLocalizationTable ParseTable(string tableId, string csv, IReadOnlyDictionary<string, string> headerMap = null, string fallbackLocale = "en-US", LocaleRegistry registry = null)
        {
            var reg = registry ?? LocaleRegistry.Default;
            var rows = ParseRows(csv);
            if (rows.Count == 0) return new InMemoryLocalizationTable(tableId, Array.Empty<string>(), Array.Empty<LocalizationEntryRecord>(), fallbackLocale, reg);
            var hdr = rows[0]; var cols = new List<(int Col, string Loc)>(); var locs = new List<string>(); int notesCol = -1;
            for (int c = 1; c < hdr.Length; c++)
            {
                string raw = (hdr[c] ?? "").Trim(); if (raw.Length == 0) continue;
                if (raw.Equals("Notes", StringComparison.OrdinalIgnoreCase) || raw.Equals("Comment", StringComparison.OrdinalIgnoreCase)) { notesCol = c; continue; }
                string m = (headerMap != null && headerMap.TryGetValue(raw, out string ov)) ? ov : (reg.TryGetProfile(raw, out var p) ? p.CanonicalCode : LocaleId.Normalize(raw));
                if (m.Length > 0) { cols.Add((c, m)); if (!locs.Contains(m)) locs.Add(m); }
            }
            var entries = new List<LocalizationEntryRecord>(rows.Count - 1); var dupes = new List<DuplicateKeyRecord>(); var firstRow = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int r = 1; r < rows.Count; r++)
            {
                var row = rows[r]; string key = row.Length > 0 ? (row[0] ?? "").Trim() : ""; if (key.Length == 0) continue;
                if (!firstRow.TryGetValue(key, out int prev)) firstRow[key] = r + 1; else dupes.Add(new DuplicateKeyRecord(key, prev, r + 1));
                var vals = new Dictionary<string, string>(cols.Count, StringComparer.OrdinalIgnoreCase);
                foreach (var (col, loc) in cols) vals[loc] = col < row.Length ? (row[col] ?? "") : "";
                entries.Add(new LocalizationEntryRecord(key, vals, notesCol >= 0 && notesCol < row.Length ? row[notesCol] : ""));
            }
            return new InMemoryLocalizationTable(tableId, locs, entries, fallbackLocale, reg, dupes);
        }

        public static string SerializeTable(ILocalizationTableSnapshot table, string keyColumnHeader = "Field", IReadOnlyList<string> explicitLocales = null)
        {
            if (table == null) return "";
            var locs = explicitLocales != null && explicitLocales.Count > 0 ? explicitLocales : table.Locales;
            var rows = new List<IReadOnlyList<string>>(table.Keys.Count + 1) { new[] { string.IsNullOrWhiteSpace(keyColumnHeader) ? "Field" : keyColumnHeader }.Concat(locs).ToArray() };
            foreach (var k in table.Keys) rows.Add(new[] { k }.Concat(locs.Select(l => table.TryGetExact(k, l, out string v) ? (v ?? "") : "")).ToArray());
            return SerializeRows(rows);
        }
    }

    public readonly struct LocalizationMergeResult
    {
        public LocalizationMergeResult(int updatedCells, int addedKeys, int skippedEmpty, IReadOnlyList<string> warnings)
        { UpdatedCells = updatedCells; AddedKeys = addedKeys; SkippedEmpty = skippedEmpty; Warnings = warnings ?? Array.Empty<string>(); }
        public int UpdatedCells { get; }
        public int AddedKeys { get; }
        public int SkippedEmpty { get; }
        public IReadOnlyList<string> Warnings { get; }
    }

    /// <summary>Incremental translator handoff toolkit: export missing/stale cells with source-hash concurrency guards and safely merge one locale column back.</summary>
    public static class LocalizationSyncCodec
    {
        /// <summary>Deterministic 8-hex FNV-1a hash of normalized reference text used to detect concurrent source edits during delta merge.</summary>
        public static string ComputeSourceHash(string text)
        {
            string norm = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
            uint hash = 2166136261u;
            byte[] bytes = Encoding.UTF8.GetBytes(norm);
            for (int i = 0; i < bytes.Length; i++)
            {
                hash ^= bytes[i];
                hash *= 16777619u;
            }
            return hash.ToString("x8", CultureInfo.InvariantCulture);
        }

        public static string ExportDeltaCsv(ILocalizationCatalog catalog, string targetLocale, string referenceLocale = null, bool includeExisting = false, string onlyTableId = null)
        {
            if (catalog == null) return "";
            string target = LocaleId.Normalize(targetLocale), refLoc = LocaleId.Normalize(string.IsNullOrWhiteSpace(referenceLocale) ? catalog.ReferenceLocale : referenceLocale);
            var rows = new List<IReadOnlyList<string>> { new[] { "TableId", "Key", $"Reference({refLoc})", $"Translation({target})", "SourceHash", "Notes" } };
            foreach (var tid in catalog.TableIds)
            {
                if (!string.IsNullOrWhiteSpace(onlyTableId) && !tid.Equals(onlyTableId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!catalog.TryGetTable(tid, out var tbl)) continue;
                var mem = tbl as InMemoryLocalizationTable;
                foreach (var k in tbl.Keys)
                {
                    tbl.TryGetExact(k, refLoc, out string rv); if (string.IsNullOrWhiteSpace(rv)) continue;
                    tbl.TryGetExact(k, target, out string cv); if (!includeExisting && !string.IsNullOrWhiteSpace(cv)) continue;
                    rows.Add(new[] { tid, k, rv, cv ?? "", ComputeSourceHash(rv), mem != null && mem.TryGetRecord(k, out var rec) ? rec.Notes : "" });
                }
            }
            return LocalizationCsvCodec.SerializeRows(rows);
        }

        public static InMemoryLocalizationTable MergeDeltaCsv(ILocalizationTableSnapshot baseTable, string deltaCsv, string targetLocale, out LocalizationMergeResult result, bool allowNewKeys = false, string referenceLocale = null, bool requireExplicitTableId = false)
        {
            if (baseTable == null) throw new ArgumentNullException(nameof(baseTable));
            string target = LocaleId.Normalize(targetLocale);
            var warnings = new List<string>(); var incoming = new Dictionary<string, string>(StringComparer.Ordinal); int skipped = 0;
            var allRows = LocalizationCsvCodec.ParseRows(deltaCsv);
            if (allRows.Count < 2)
            {
                result = new LocalizationMergeResult(0, 0, 0, warnings);
                return CloneTable(baseTable);
            }

            // Inspect header row: validate Translation(<loc>) matches targetLocale & locate optional SourceHash / Reference(<refLoc>) columns.
            var hdr = allRows[0];
            int cTid = 0, cKey = 1, cRef = 2, cTrans = 3, cHash = -1;
            string declaredRefLoc = LocaleId.Normalize(referenceLocale);
            string declaredTargetLoc = "";
            for (int c = 0; c < hdr.Length; c++)
            {
                string h = (hdr[c] ?? "").Trim();
                if (h.Equals("TableId", StringComparison.OrdinalIgnoreCase)) cTid = c;
                else if (h.Equals("Key", StringComparison.OrdinalIgnoreCase) || h.Equals("Field", StringComparison.OrdinalIgnoreCase)) cKey = c;
                else if (h.Equals("SourceHash", StringComparison.OrdinalIgnoreCase)) cHash = c;
                else if (h.StartsWith("Reference(", StringComparison.OrdinalIgnoreCase) && h.EndsWith(")", StringComparison.Ordinal))
                {
                    cRef = c;
                    if (string.IsNullOrEmpty(declaredRefLoc))
                        declaredRefLoc = LocaleId.Normalize(h.Substring("Reference(".Length, h.Length - "Reference(".Length - 1));
                }
                else if (h.StartsWith("Translation(", StringComparison.OrdinalIgnoreCase) && h.EndsWith(")", StringComparison.Ordinal))
                {
                    cTrans = c;
                    declaredTargetLoc = LocaleId.Normalize(h.Substring("Translation(".Length, h.Length - "Translation(".Length - 1));
                }
            }

            if (!string.IsNullOrEmpty(declaredTargetLoc) && !string.Equals(declaredTargetLoc, target, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"Rejected delta CSV for '{baseTable.TableId}': header declares Translation({declaredTargetLoc}) but targetLocale is '{target}'.");
                result = new LocalizationMergeResult(0, 0, 0, warnings);
                return CloneTable(baseTable);
            }

            var seenKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in allRows.Skip(1))
            {
                if (row.Length <= cTrans) continue;
                string tid = cTid < row.Length ? (row[cTid] ?? "").Trim() : "";
                if (tid.Length == 0 && requireExplicitTableId)
                {
                    warnings.Add($"Rejected delta row with empty TableId while merging '{baseTable.TableId}' [{target}].");
                    continue;
                }
                if (tid.Length > 0 && !tid.Equals(baseTable.TableId, StringComparison.OrdinalIgnoreCase)) continue;
                string key = cKey < row.Length ? (row[cKey] ?? "").Trim() : "";
                string val = row[cTrans] ?? "";
                if (key.Length == 0 || string.IsNullOrWhiteSpace(val)) { skipped++; continue; }
                if (!seenKeys.Add(key))
                {
                    warnings.Add($"Rejected duplicate delta key '{baseTable.TableId}/{key}' [{target}].");
                    continue;
                }
                if (cHash >= 0 && cHash < row.Length && !string.IsNullOrWhiteSpace(row[cHash]) && !string.IsNullOrEmpty(declaredRefLoc))
                {
                    string expectedHash = row[cHash].Trim();
                    if (baseTable.TryGetExact(key, declaredRefLoc, out string liveRef))
                    {
                        string liveHash = ComputeSourceHash(liveRef);
                        if (!string.Equals(expectedHash, liveHash, StringComparison.OrdinalIgnoreCase))
                        {
                            warnings.Add($"Rejected stale '{baseTable.TableId}/{key}' [{target}]: source text [{declaredRefLoc}] changed (hash {expectedHash} != {liveHash}).");
                            continue;
                        }
                    }
                }
                if (LinguisticLinters.ContainsLiteralEscapeArtifact(val, out string esc)) { warnings.Add($"Rejected '{baseTable.TableId}/{key}' [{target}]: literal escape '{esc}'."); continue; }
                incoming[key] = val;
            }
            var locs = baseTable.Locales.Concat(new[] { target }).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var entries = new List<LocalizationEntryRecord>(); var seen = new HashSet<string>(StringComparer.Ordinal);
            var mem = baseTable as InMemoryLocalizationTable; int updated = 0, added = 0;
            foreach (var k in baseTable.Keys)
            {
                seen.Add(k);
                var vals = locs.ToDictionary(l => l, l => baseTable.TryGetExact(k, l, out string v) ? (v ?? "") : "", StringComparer.OrdinalIgnoreCase);
                if (incoming.TryGetValue(k, out string next) && !string.Equals(vals[target], next, StringComparison.Ordinal)) { vals[target] = next; updated++; }
                entries.Add(new LocalizationEntryRecord(k, vals, mem != null && mem.TryGetRecord(k, out var rec) ? rec.Notes : ""));
            }
            if (allowNewKeys)
                foreach (var p in incoming) if (seen.Add(p.Key)) { entries.Add(new LocalizationEntryRecord(p.Key, new Dictionary<string, string> { [target] = p.Value })); added++; }
            result = new LocalizationMergeResult(updated, added, skipped, warnings);
            return new InMemoryLocalizationTable(baseTable.TableId, locs, entries);
        }

        private static InMemoryLocalizationTable CloneTable(ILocalizationTableSnapshot src)
        {
            if (src is InMemoryLocalizationTable m) return m;
            var locs = src.Locales.ToList();
            var entries = src.Keys.Select(k => new LocalizationEntryRecord(k, locs.ToDictionary(l => l, l => src.TryGetExact(k, l, out string v) ? (v ?? "") : "", StringComparer.OrdinalIgnoreCase))).ToList();
            return new InMemoryLocalizationTable(src.TableId, locs, entries);
        }
    }

    /// <summary>Compact zero-dependency RFC-8259 JSON parser and serializer for portable netstandard2.1 artifacts.</summary>
    public static class LocalizationJsonCodec
    {
        public static object Parse(string json) { if (string.IsNullOrWhiteSpace(json)) return null; int i = 0; return Read(json, ref i); }
        public static string Serialize(object value, bool indented = true) { var sb = new StringBuilder(256); Write(sb, value, indented, 0); return sb.ToString(); }

        private static object Read(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{')
            {
                i++; var d = new Dictionary<string, object>(StringComparer.Ordinal);
                while (i < s.Length) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; if (s[i] == '}') { i++; return d; } string k = ReadStr(s, ref i); while (i < s.Length && char.IsWhiteSpace(s[i])) i++; i++; d[k] = Read(s, ref i); while (i < s.Length && char.IsWhiteSpace(s[i])) i++; if (s[i] == ',') i++; }
                return d;
            }
            if (c == '[')
            {
                i++; var l = new List<object>();
                while (i < s.Length) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; if (s[i] == ']') { i++; return l; } l.Add(Read(s, ref i)); while (i < s.Length && char.IsWhiteSpace(s[i])) i++; if (s[i] == ',') i++; }
                return l;
            }
            if (c == '"') return ReadStr(s, ref i);
            if (c == 't') { i += 4; return true; }
            if (c == 'f') { i += 5; return false; }
            if (c == 'n') { i += 4; return null; }
            int st = i; while (i < s.Length && "-0123456789.eE+".IndexOf(s[i]) >= 0) i++;
            return double.Parse(s.Substring(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static string ReadStr(string s, ref int i)
        {
            i++; var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++]; if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                if (e == 'u') { sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16)); i += 4; }
                else sb.Append(e switch { '"' => '"', '\\' => '\\', '/' => '/', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => e });
            }
            throw new FormatException("Unterminated JSON string.");
        }

        private static void Write(StringBuilder sb, object v, bool ind, int d)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (v is string str) { WriteStr(sb, str); return; }
            if (v is int or long or short or byte) { sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return; }
            if (v is float or double or decimal) { sb.Append(Convert.ToDouble(v, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture)); return; }
            if (v is IDictionary<string, object> dict)
            {
                sb.Append('{'); int n = 0;
                foreach (var p in dict) { if (n++ > 0) sb.Append(','); if (ind) { sb.Append('\n').Append(' ', (d + 1) * 2); } WriteStr(sb, p.Key); sb.Append(ind ? ": " : ":"); Write(sb, p.Value, ind, d + 1); }
                if (n > 0 && ind) sb.Append('\n').Append(' ', d * 2); sb.Append('}'); return;
            }
            if (v is IEnumerable seq)
            {
                sb.Append('['); int n = 0;
                foreach (var item in seq) { if (n++ > 0) sb.Append(','); if (ind) { sb.Append('\n').Append(' ', (d + 1) * 2); } Write(sb, item, ind, d + 1); }
                if (n > 0 && ind) sb.Append('\n').Append(' ', d * 2); sb.Append(']'); return;
            }
            WriteStr(sb, v.ToString());
        }

        private static void WriteStr(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s) sb.Append(c switch { '"' => "\\\"", '\\' => "\\\\", '\b' => "\\b", '\f' => "\\f", '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ => c < 0x20 ? "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture) : c.ToString() });
            sb.Append('"');
        }
    }
}
