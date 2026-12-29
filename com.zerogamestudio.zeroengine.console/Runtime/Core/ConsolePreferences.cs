using System;
using System.Collections.Generic;

namespace ZeroEngine.Console
{
    /// <summary>
    /// Output severity filter applied by interactive console views.
    /// </summary>
    public enum ConsoleOutputLevelFilter
    {
        All = 0,
        WarningsAndErrors = 1,
        ErrorsOnly = 2
    }

    /// <summary>
    /// Pure C# serializable user preferences persisted across console sessions
    /// (history, pinned quick commands, font size, panel geometry, and log filter).
    /// </summary>
    [Serializable]
    public sealed class ConsolePreferencesData
    {
        public const int CurrentSchemaVersion = 1;
        public const int MaxPersistedHistory = 64;
        public const int MaxPinnedCommands = 16;
        public const float DefaultPanelWidth = 980f;
        public const float DefaultPanelHeight = 540f;

        public int SchemaVersion = CurrentSchemaVersion;
        public int FontSize = 16;
        public float PanelWidth = DefaultPanelWidth;
        public float PanelHeight = DefaultPanelHeight;
        public bool HasCustomPosition;
        public float PanelX = 16f;
        public float PanelY = 16f;
        public bool IsMaximized;
        public int OutputLevelFilter;
        public List<string> History = new List<string>();
        public List<string> PinnedCommands = new List<string>();

        public ConsolePreferencesData Clone()
        {
            return new ConsolePreferencesData
            {
                SchemaVersion = SchemaVersion,
                FontSize = FontSize,
                PanelWidth = PanelWidth,
                PanelHeight = PanelHeight,
                HasCustomPosition = HasCustomPosition,
                PanelX = PanelX,
                PanelY = PanelY,
                IsMaximized = IsMaximized,
                OutputLevelFilter = OutputLevelFilter,
                History = History != null ? new List<string>(History) : new List<string>(),
                PinnedCommands = PinnedCommands != null ? new List<string>(PinnedCommands) : new List<string>()
            };
        }

        public void Normalize()
        {
            SchemaVersion = CurrentSchemaVersion;
            FontSize = Math.Max(12, Math.Min(28, FontSize <= 0 ? 16 : FontSize));
            if (float.IsNaN(PanelWidth) || float.IsInfinity(PanelWidth) || PanelWidth < 320f) PanelWidth = DefaultPanelWidth;
            if (float.IsNaN(PanelHeight) || float.IsInfinity(PanelHeight) || PanelHeight < 240f) PanelHeight = DefaultPanelHeight;
            if (float.IsNaN(PanelX) || float.IsInfinity(PanelX)) { HasCustomPosition = false; PanelX = 16f; }
            if (float.IsNaN(PanelY) || float.IsInfinity(PanelY)) { HasCustomPosition = false; PanelY = 16f; }
            if (OutputLevelFilter < 0 || OutputLevelFilter > (int)ConsoleOutputLevelFilter.ErrorsOnly)
                OutputLevelFilter = 0;

            History = NormalizeLines(History, MaxPersistedHistory, deduplicateConsecutiveOnly: true);
            PinnedCommands = NormalizeLines(PinnedCommands, MaxPinnedCommands, deduplicateConsecutiveOnly: false);
        }

        private static List<string> NormalizeLines(List<string> source, int capacity, bool deduplicateConsecutiveOnly)
        {
            var result = new List<string>();
            if (source == null || source.Count == 0) return result;

            var seen = deduplicateConsecutiveOnly ? null : new HashSet<string>(StringComparer.Ordinal);
            string previous = null;
            for (int i = 0; i < source.Count; i++)
            {
                string raw = source[i];
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string trimmed = raw.Trim();
                if (trimmed.Length > ConsoleLexer.MaximumLineLength) continue;
                if (deduplicateConsecutiveOnly)
                {
                    if (string.Equals(previous, trimmed, StringComparison.Ordinal)) continue;
                    previous = trimmed;
                }
                else
                {
                    if (!seen.Add(trimmed)) continue;
                }
                result.Add(trimmed);
            }

            if (result.Count > capacity)
                result.RemoveRange(0, result.Count - capacity);
            return result;
        }
    }

    public interface IConsolePreferencesStore
    {
        bool TryLoad(out ConsolePreferencesData data);
        void Save(ConsolePreferencesData data);
    }

    /// <summary>
    /// Deterministic in-memory preferences store for unit/PlayMode tests and isolated sessions.
    /// </summary>
    public sealed class InMemoryConsolePreferencesStore : IConsolePreferencesStore
    {
        private ConsolePreferencesData saved;
        public int SaveCount { get; private set; }

        public bool TryLoad(out ConsolePreferencesData data)
        {
            if (saved == null)
            {
                data = null;
                return false;
            }
            data = saved.Clone();
            data.Normalize();
            return true;
        }

        public void Save(ConsolePreferencesData data)
        {
            if (data == null)
            {
                saved = null;
                return;
            }
            var copy = data.Clone();
            copy.Normalize();
            saved = copy;
            SaveCount++;
        }
    }
}
