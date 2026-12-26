using System;
using System.Collections.Generic;

namespace ZeroEngine.Narrative.Editor.QuestProduction
{
    public enum ZEQuestLocalizationKeyKind
    {
        Title,
        Objective,
        Alert,
        State,
        Other
    }

    public enum ZEQuestLocalizationSyncMode
    {
        CsvOnly,
        TableOnly,
        CsvAndTable
    }

    public readonly struct ZEQuestLocalizationKey
    {
        public ZEQuestLocalizationKey(
            string key,
            string questId = "",
            ZEQuestLocalizationKeyKind kind = ZEQuestLocalizationKeyKind.Other,
            string sourceId = "")
        {
            Key = key ?? string.Empty;
            QuestId = questId ?? string.Empty;
            Kind = kind;
            SourceId = sourceId ?? string.Empty;
        }

        public string Key { get; }
        public string QuestId { get; }
        public ZEQuestLocalizationKeyKind Kind { get; }
        public string SourceId { get; }
    }

    public readonly struct ZEQuestLocalizationStatus
    {
        public ZEQuestLocalizationStatus(bool hasKey, bool hasText)
        {
            HasKey = hasKey;
            HasText = hasText;
        }

        public bool HasKey { get; }
        public bool HasText { get; }
    }

    public readonly struct ZEQuestLocalizationSyncResult
    {
        public static readonly ZEQuestLocalizationSyncResult Empty = new ZEQuestLocalizationSyncResult(0, 0, 0);

        public ZEQuestLocalizationSyncResult(int csvKeysAdded, int tableKeysAdded, int existingKeysSkipped)
        {
            CsvKeysAdded = csvKeysAdded;
            TableKeysAdded = tableKeysAdded;
            ExistingKeysSkipped = existingKeysSkipped;
        }

        public int CsvKeysAdded { get; }
        public int TableKeysAdded { get; }
        public int ExistingKeysSkipped { get; }
    }

    public readonly struct ZEQuestLocalizationExportResult
    {
        public ZEQuestLocalizationExportResult(string path, int exportedKeys)
        {
            Path = path ?? string.Empty;
            ExportedKeys = exportedKeys;
        }

        public string Path { get; }
        public int ExportedKeys { get; }
    }

    public sealed class ZEQuestLocalizationImportEntry
    {
        public ZEQuestLocalizationImportEntry(
            ZEQuestLocalizationKey key,
            IReadOnlyDictionary<string, string> textByLanguage)
        {
            Key = key;
            TextByLanguage = CopyTextByLanguage(textByLanguage);
        }

        public ZEQuestLocalizationKey Key { get; }
        public IReadOnlyDictionary<string, string> TextByLanguage { get; }

        public string GetText(string language)
        {
            return TextByLanguage.TryGetValue(language ?? string.Empty, out var text)
                ? text
                : string.Empty;
        }

        private static IReadOnlyDictionary<string, string> CopyTextByLanguage(
            IReadOnlyDictionary<string, string> textByLanguage)
        {
            if (textByLanguage == null || textByLanguage.Count == 0)
                return new Dictionary<string, string>();

            var copy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in textByLanguage)
                copy[pair.Key ?? string.Empty] = pair.Value ?? string.Empty;
            return copy;
        }
    }

    public sealed class ZEQuestLocalizationImportPreview
    {
        public ZEQuestLocalizationImportPreview(string path, IReadOnlyList<ZEQuestLocalizationKey> keys)
        {
            Path = path ?? string.Empty;
            Keys = keys ?? Array.Empty<ZEQuestLocalizationKey>();
            Entries = CreateEmptyEntries(Keys);
        }

        public ZEQuestLocalizationImportPreview(
            string path,
            IReadOnlyList<ZEQuestLocalizationImportEntry> entries)
        {
            Path = path ?? string.Empty;
            Entries = entries ?? Array.Empty<ZEQuestLocalizationImportEntry>();
            Keys = ExtractKeys(Entries);
        }

        public string Path { get; }
        public IReadOnlyList<ZEQuestLocalizationKey> Keys { get; }
        public IReadOnlyList<ZEQuestLocalizationImportEntry> Entries { get; }

        private static IReadOnlyList<ZEQuestLocalizationImportEntry> CreateEmptyEntries(
            IReadOnlyList<ZEQuestLocalizationKey> keys)
        {
            if (keys == null || keys.Count == 0)
                return Array.Empty<ZEQuestLocalizationImportEntry>();

            var entries = new ZEQuestLocalizationImportEntry[keys.Count];
            for (var i = 0; i < keys.Count; i++)
                entries[i] = new ZEQuestLocalizationImportEntry(keys[i], null);
            return entries;
        }

        private static IReadOnlyList<ZEQuestLocalizationKey> ExtractKeys(
            IReadOnlyList<ZEQuestLocalizationImportEntry> entries)
        {
            if (entries == null || entries.Count == 0)
                return Array.Empty<ZEQuestLocalizationKey>();

            var keys = new ZEQuestLocalizationKey[entries.Count];
            for (var i = 0; i < entries.Count; i++)
                keys[i] = entries[i] != null ? entries[i].Key : new ZEQuestLocalizationKey(string.Empty);
            return keys;
        }
    }

    public readonly struct ZEQuestLocalizationImportResult
    {
        public ZEQuestLocalizationImportResult(int fieldsUpdated, int fieldsSkipped)
        {
            FieldsUpdated = fieldsUpdated;
            FieldsSkipped = fieldsSkipped;
        }

        public int FieldsUpdated { get; }
        public int FieldsSkipped { get; }
    }

    public interface IZEQuestLocalizationBackend
    {
        ZEQuestLocalizationStatus GetStatus(ZEQuestLocalizationKey key);
        ZEQuestLocalizationSyncResult EnsureKeys(IEnumerable<ZEQuestLocalizationKey> keys, ZEQuestLocalizationSyncMode mode);
        ZEQuestLocalizationExportResult ExportMissing(IEnumerable<ZEQuestLocalizationKey> keys, string path);
        ZEQuestLocalizationImportPreview PreviewImport(string path);
        ZEQuestLocalizationImportResult Import(ZEQuestLocalizationImportPreview preview);
    }
}
