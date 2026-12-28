using System;
using System.Collections.Generic;
using UnityEngine;

namespace ZeroEngine.Display
{
    /// <summary>
    /// Inline multi-language text with deterministic locale fallback and validation.
    /// Keeps cursor catalog assets self-contained without requiring external localization tables.
    /// </summary>
    [Serializable]
    public sealed class CursorLocalizedText
    {
        [SerializeField] private string fallbackText = string.Empty;
        [SerializeField] private List<CursorLocalizedTextEntry> localizedValues = new List<CursorLocalizedTextEntry>();

        public CursorLocalizedText()
        {
        }

        public CursorLocalizedText(string fallbackText, IEnumerable<CursorLocalizedTextEntry> entries = null)
        {
            this.fallbackText = fallbackText ?? string.Empty;
            if (entries != null)
            {
                foreach (CursorLocalizedTextEntry entry in entries)
                {
                    if (entry != null)
                        localizedValues.Add(entry);
                }
            }
        }

        public string FallbackText => fallbackText ?? string.Empty;

        public IReadOnlyList<CursorLocalizedTextEntry> LocalizedValues =>
            localizedValues ?? (IReadOnlyList<CursorLocalizedTextEntry>)Array.Empty<CursorLocalizedTextEntry>();

        public void SetValue(string languageCode, string text)
        {
            if (string.IsNullOrWhiteSpace(languageCode))
                return;

            localizedValues ??= new List<CursorLocalizedTextEntry>();
            for (int i = 0; i < localizedValues.Count; i++)
            {
                CursorLocalizedTextEntry entry = localizedValues[i];
                if (entry != null && string.Equals(entry.LanguageCode, languageCode, StringComparison.OrdinalIgnoreCase))
                {
                    localizedValues[i] = new CursorLocalizedTextEntry(languageCode, text);
                    return;
                }
            }

            localizedValues.Add(new CursorLocalizedTextEntry(languageCode, text));
        }

        public string Resolve(string languageCode, string finalFallback = "")
        {
            if (!string.IsNullOrWhiteSpace(languageCode) && localizedValues != null)
            {
                for (int i = 0; i < localizedValues.Count; i++)
                {
                    CursorLocalizedTextEntry entry = localizedValues[i];
                    if (entry != null &&
                        string.Equals(entry.LanguageCode, languageCode, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(entry.Text))
                    {
                        return entry.Text;
                    }
                }

                // Match language prefix (e.g. "en" -> "en-US") if exact locale wasn't authored.
                int dashIndex = languageCode.IndexOf('-');
                string prefix = dashIndex > 0 ? languageCode.Substring(0, dashIndex) : languageCode;
                for (int i = 0; i < localizedValues.Count; i++)
                {
                    CursorLocalizedTextEntry entry = localizedValues[i];
                    if (entry == null || string.IsNullOrWhiteSpace(entry.LanguageCode) || string.IsNullOrWhiteSpace(entry.Text))
                        continue;

                    if (entry.LanguageCode.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                        (entry.LanguageCode.Length == prefix.Length || entry.LanguageCode[prefix.Length] == '-'))
                    {
                        return entry.Text;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(fallbackText))
                return fallbackText;

            if (localizedValues != null)
            {
                for (int i = 0; i < localizedValues.Count; i++)
                {
                    CursorLocalizedTextEntry entry = localizedValues[i];
                    if (entry != null &&
                        string.Equals(entry.LanguageCode, "zh-CN", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(entry.Text))
                    {
                        return entry.Text;
                    }
                }

                for (int i = 0; i < localizedValues.Count; i++)
                {
                    CursorLocalizedTextEntry entry = localizedValues[i];
                    if (entry != null && !string.IsNullOrWhiteSpace(entry.Text))
                        return entry.Text;
                }
            }

            return finalFallback ?? string.Empty;
        }

        public bool Validate(out string reason)
        {
            var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasText = !string.IsNullOrWhiteSpace(fallbackText);
            if (localizedValues != null)
            {
                for (int i = 0; i < localizedValues.Count; i++)
                {
                    CursorLocalizedTextEntry entry = localizedValues[i];
                    if (entry == null || string.IsNullOrWhiteSpace(entry.LanguageCode))
                    {
                        reason = "language code is empty";
                        return false;
                    }

                    if (!languages.Add(entry.LanguageCode))
                    {
                        reason = $"language code is duplicated: '{entry.LanguageCode}'";
                        return false;
                    }

                    hasText |= !string.IsNullOrWhiteSpace(entry.Text);
                }
            }

            reason = hasText ? string.Empty : "all texts are empty";
            return hasText;
        }
    }

    [Serializable]
    public sealed class CursorLocalizedTextEntry
    {
        [SerializeField] private string languageCode = string.Empty;
        [SerializeField] private string text = string.Empty;

        public CursorLocalizedTextEntry()
        {
        }

        public CursorLocalizedTextEntry(string languageCode, string text)
        {
            this.languageCode = languageCode ?? string.Empty;
            this.text = text ?? string.Empty;
        }

        public string LanguageCode => languageCode ?? string.Empty;
        public string Text => text ?? string.Empty;
    }
}
