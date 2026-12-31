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
    /// Structured pinned quick-command entry preserving explicit optional label and exact command text.
    /// </summary>
    [Serializable]
    public sealed class ConsolePinnedCommand
    {
        public string Label = string.Empty;
        public string Command = string.Empty;

        public ConsolePinnedCommand() { }

        public ConsolePinnedCommand(string label, string command)
        {
            Label = label ?? string.Empty;
            Command = command ?? string.Empty;
        }

        public ConsolePinnedCommand Clone() => new ConsolePinnedCommand(Label, Command);

        public string DisplayLabel
        {
            get
            {
                string trimmedLabel = (Label ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(trimmedLabel)) return trimmedLabel;
                string cmd = (Command ?? string.Empty).Trim();
                if (cmd.Length <= 20) return cmd;
                int cut = 19;
                if (char.IsHighSurrogate(cmd[cut - 1])) cut--;
                return cmd.Substring(0, cut) + "…";
            }
        }

        /// <summary>
        /// Parses a developer-supplied default entry (<c>"Label|command"</c> or plain <c>"command"</c>).
        /// Only splits on <c>|</c> when no quote precedes it so quoted arguments are never corrupted.
        /// </summary>
        public static bool TryParseDefaultEntry(string raw, out ConsolePinnedCommand entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            if (trimmed.Length > ConsoleLexer.MaximumLineLength) return false;
            int sep = trimmed.IndexOf('|');
            if (sep > 0 && sep < trimmed.Length - 1)
            {
                bool hasQuoteBefore = false;
                for (int i = 0; i < sep; i++)
                {
                    if (trimmed[i] == '"' || trimmed[i] == '\'') { hasQuoteBefore = true; break; }
                }
                if (!hasQuoteBefore)
                {
                    string lbl = trimmed.Substring(0, sep).Trim();
                    string cmd = trimmed.Substring(sep + 1).Trim();
                    if (!string.IsNullOrEmpty(lbl) && !string.IsNullOrEmpty(cmd))
                    {
                        entry = new ConsolePinnedCommand(lbl, cmd);
                        return true;
                    }
                }
            }
            entry = new ConsolePinnedCommand(string.Empty, trimmed);
            return true;
        }

        /// <summary>
        /// Conservatively migrates legacy v1 user-saved <c>PinnedCommands</c> entries:
        /// only splits <c>label|command</c> when the left side is a short, whitespace-free, quote-free,
        /// non-hyphenated label (e.g. <c>"快照|ze-snapshot"</c>); ambiguous inputs containing spaces or
        /// command-like tokens (e.g. <c>"ze-help a|ze-clear"</c>) are preserved verbatim as raw commands.
        /// </summary>
        public static bool TryMigrateLegacyEntry(string raw, out ConsolePinnedCommand entry)
        {
            entry = null;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string trimmed = raw.Trim();
            if (trimmed.Length > ConsoleLexer.MaximumLineLength) return false;
            int sep = trimmed.IndexOf('|');
            if (sep > 0 && sep < trimmed.Length - 1)
            {
                string rawLeft = trimmed.Substring(0, sep);
                string right = trimmed.Substring(sep + 1).Trim();
                bool looksLikeLabel = rawLeft.Length > 0 && rawLeft.Length <= 16 && !string.IsNullOrEmpty(right);
                for (int i = 0; looksLikeLabel && i < rawLeft.Length; i++)
                {
                    char c = rawLeft[i];
                    if (char.IsWhiteSpace(c) || c == '"' || c == '\'' || c == '-' || c == '/' || c == '\\' || c == '|')
                        looksLikeLabel = false;
                }
                if (looksLikeLabel)
                {
                    entry = new ConsolePinnedCommand(rawLeft, right);
                    return true;
                }
            }
            entry = new ConsolePinnedCommand(string.Empty, trimmed);
            return true;
        }

        public string ToLegacyString()
        {
            string lbl = (Label ?? string.Empty).Trim();
            string cmd = (Command ?? string.Empty).Trim();
            return string.IsNullOrEmpty(lbl) ? cmd : lbl + "|" + cmd;
        }
    }

    /// <summary>
    /// Pure C# serializable user preferences persisted across console sessions
    /// (history, pinned quick commands, font size, panel geometry, and log filter).
    /// </summary>
    [Serializable]
    public sealed class ConsolePreferencesData
    {
        public const int CurrentSchemaVersion = 2;
        public const int MaxPersistedHistory = 64;
        public const int MaxPinnedCommands = 16;
        public const float DefaultPanelWidth = 980f;
        public const float DefaultPanelHeight = 540f;
        public const float MinPanelWidth = 460f;
        public const float MinPanelHeight = 300f;

        public int SchemaVersion = CurrentSchemaVersion;
        public int FontSize = 16;
        public float PanelWidth = DefaultPanelWidth;
        public float PanelHeight = DefaultPanelHeight;
        public bool HasCustomPosition;
        public float PanelX = 16f;
        public float PanelY = 16f;
        public bool IsMaximized;
        public bool HasCustomizedPins;
        public int OutputLevelFilter;
        public int ActiveViewMode;
        public List<string> History = new List<string>();
        public List<string> PinnedCommands = new List<string>();
        public List<ConsolePinnedCommand> PinnedEntries = new List<ConsolePinnedCommand>();

        public ConsolePreferencesData Clone()
        {
            var clonedEntries = new List<ConsolePinnedCommand>();
            if (PinnedEntries != null)
            {
                for (int i = 0; i < PinnedEntries.Count; i++)
                    if (PinnedEntries[i] != null) clonedEntries.Add(PinnedEntries[i].Clone());
            }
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
                HasCustomizedPins = HasCustomizedPins,
                OutputLevelFilter = OutputLevelFilter,
                ActiveViewMode = ActiveViewMode,
                History = History != null ? new List<string>(History) : new List<string>(),
                PinnedCommands = PinnedCommands != null ? new List<string>(PinnedCommands) : new List<string>(),
                PinnedEntries = clonedEntries
            };
        }

        public void Normalize()
        {
            NormalizeScalars();
            History = NormalizeLines(History, MaxPersistedHistory, deduplicateConsecutiveOnly: true);

            var normalizedEntries = NormalizePinnedEntries();
            if (normalizedEntries.Count > MaxPinnedCommands)
                normalizedEntries.RemoveRange(0, normalizedEntries.Count - MaxPinnedCommands);

            PinnedEntries = normalizedEntries;
            PinnedCommands = new List<string>(normalizedEntries.Count);
            for (int i = 0; i < normalizedEntries.Count; i++)
                PinnedCommands.Add(normalizedEntries[i].ToLegacyString());
        }

        private void NormalizeScalars()
        {
            SchemaVersion = CurrentSchemaVersion;
            FontSize = Math.Max(12, Math.Min(28, FontSize <= 0 ? 16 : FontSize));
            if (float.IsNaN(PanelWidth) || float.IsInfinity(PanelWidth) || PanelWidth < MinPanelWidth) PanelWidth = DefaultPanelWidth;
            if (float.IsNaN(PanelHeight) || float.IsInfinity(PanelHeight) || PanelHeight < MinPanelHeight) PanelHeight = DefaultPanelHeight;
            if (float.IsNaN(PanelX) || float.IsInfinity(PanelX)) { HasCustomPosition = false; PanelX = 16f; }
            if (float.IsNaN(PanelY) || float.IsInfinity(PanelY)) { HasCustomPosition = false; PanelY = 16f; }
            if (OutputLevelFilter < 0 || OutputLevelFilter > (int)ConsoleOutputLevelFilter.ErrorsOnly) OutputLevelFilter = 0;
            if (ActiveViewMode < 0 || ActiveViewMode > (int)ConsoleViewMode.Commands) ActiveViewMode = 0;
        }

        private List<ConsolePinnedCommand> NormalizePinnedEntries()
        {
            var normalizedEntries = new List<ConsolePinnedCommand>();
            var seenCommands = new HashSet<string>(StringComparer.Ordinal);
            if (PinnedEntries != null && PinnedEntries.Count > 0)
            {
                for (int i = 0; i < PinnedEntries.Count; i++)
                {
                    var item = PinnedEntries[i];
                    if (item == null || string.IsNullOrWhiteSpace(item.Command)) continue;
                    string cmd = item.Command.Trim();
                    if (cmd.Length > ConsoleLexer.MaximumLineLength || !seenCommands.Add(cmd)) continue;
                    string lbl = (item.Label ?? string.Empty).Trim();
                    if (lbl.Length > 64) lbl = lbl.Substring(0, 64);
                    normalizedEntries.Add(new ConsolePinnedCommand(lbl, cmd));
                }
            }
            else if (PinnedCommands != null && PinnedCommands.Count > 0)
            {
                for (int i = 0; i < PinnedCommands.Count; i++)
                {
                    if (!ConsolePinnedCommand.TryMigrateLegacyEntry(PinnedCommands[i], out var parsed)) continue;
                    if (!seenCommands.Add(parsed.Command)) continue;
                    normalizedEntries.Add(parsed);
                }
                if (normalizedEntries.Count > 0)
                    HasCustomizedPins = true;
            }
            return normalizedEntries;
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
