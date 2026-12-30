using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZeroEngine.World.Authoring
{
    public readonly struct AreaAuthoringYamlComponentBlock
    {
        public AreaAuthoringYamlComponentBlock(string source) { Source = source ?? string.Empty; }
        public string Source { get; }
        public bool Contains(string text) => !string.IsNullOrEmpty(text) && Source.Contains(text);

        public string GetScalar(string fieldName)
        {
            if (string.IsNullOrWhiteSpace(fieldName)) return string.Empty;
            var match = Regex.Match(Source, Regex.Escape(fieldName) + @":\s*(?<value>[^\r\n]+)");
            if (!match.Success) return string.Empty;
            var value = match.Groups["value"].Value.Trim();
            return value == "\"\"" ? string.Empty : value.Trim('"');
        }
    }

    public static class AreaAuthoringYamlScanner
    {
        public static IReadOnlyList<AreaAuthoringYamlComponentBlock> ExtractComponentBlocks(string yaml, string scriptGuid)
        {
            if (string.IsNullOrEmpty(yaml) || string.IsNullOrWhiteSpace(scriptGuid) || !yaml.Contains(scriptGuid))
                return Array.Empty<AreaAuthoringYamlComponentBlock>();
            var pattern = @"(?m)^\s*m_Script:\s*\{[^\r\n}]*\bguid:\s*" + Regex.Escape(scriptGuid) + @"(?:\s|,|\})";
            return yaml.Split(new[] { "--- !u!" }, StringSplitOptions.None)
                .Where(block => Regex.IsMatch(block, pattern))
                .Select(block => new AreaAuthoringYamlComponentBlock(block))
                .ToArray();
        }
    }
}
