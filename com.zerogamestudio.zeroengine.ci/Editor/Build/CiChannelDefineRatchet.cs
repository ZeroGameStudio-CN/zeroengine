using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ZeroEngine.CI
{
    public readonly struct CiChannelDefineViolation
    {
        public string RelativePath { get; }

        public int LineNumber { get; }

        public string DefineName { get; }

        public string LineText { get; }

        public CiChannelDefineViolation(string relativePath, int lineNumber, string defineName, string lineText)
        {
            RelativePath = relativePath;
            LineNumber = lineNumber;
            DefineName = defineName;
            LineText = lineText;
        }

        public override string ToString() => $"{RelativePath}:{LineNumber} [{DefineName}] {LineText}";
    }

    /// <summary>
    /// Build-time and CI source-ratchet helpers that prevent converged channel/feature defines from
    /// creeping back into global <c>BuildPlayerOptions.extraScriptingDefines</c> or production <c>#if</c>
    /// directives, protecting shared IL2CPP/Bee compilation caches across release channels.
    /// </summary>
    public static class CiChannelDefineRatchet
    {
        private static readonly Regex PreprocessorDirectiveRegex =
            new Regex(@"^\s*#\s*(?:if|elif)\b(?<expr>.*)$", RegexOptions.Compiled);

        private static readonly Regex IdentifierRegex =
            new Regex(@"\b[A-Za-z_][A-Za-z0-9_]*\b", RegexOptions.Compiled);

        public static string[] StripConvergedDefines(
            IEnumerable<string> requestedDefines,
            IReadOnlyCollection<string> convergedDefines,
            out string[] strippedDefines)
        {
            strippedDefines = Array.Empty<string>();
            if (requestedDefines == null)
                return Array.Empty<string>();

            HashSet<string> converged = convergedDefines == null || convergedDefines.Count == 0
                ? null
                : new HashSet<string>(
                    convergedDefines.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()),
                    StringComparer.Ordinal);

            var kept = new List<string>();
            List<string> stripped = null;
            var seenKept = new HashSet<string>(StringComparer.Ordinal);

            foreach (string raw in requestedDefines)
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                string token = raw.Trim();
                if (converged != null && converged.Contains(token))
                {
                    stripped ??= new List<string>();
                    if (!stripped.Contains(token, StringComparer.Ordinal))
                        stripped.Add(token);
                    continue;
                }

                if (seenKept.Add(token))
                    kept.Add(token);
            }

            if (stripped != null)
                strippedDefines = stripped.ToArray();

            return kept.ToArray();
        }

        public static IReadOnlyList<CiChannelDefineViolation> ScanSourceForForbiddenDefines(
            string rootDirectory,
            IReadOnlyCollection<string> forbiddenDefines,
            IReadOnlyCollection<string> allowedRelativePaths = null)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory))
                throw new ArgumentException("Root directory is required.", nameof(rootDirectory));
            if (!Directory.Exists(rootDirectory))
                throw new DirectoryNotFoundException($"Source scan directory does not exist: {rootDirectory}");
            if (forbiddenDefines == null || forbiddenDefines.Count == 0)
                return Array.Empty<CiChannelDefineViolation>();

            var forbidden = new HashSet<string>(
                forbiddenDefines.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()),
                StringComparer.Ordinal);
            if (forbidden.Count == 0)
                return Array.Empty<CiChannelDefineViolation>();

            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (allowedRelativePaths != null)
            {
                foreach (string rel in allowedRelativePaths)
                {
                    if (!string.IsNullOrWhiteSpace(rel))
                        allowed.Add(NormalizeRelativePath(rel));
                }
            }

            string fullRoot = Path.GetFullPath(rootDirectory);
            var violations = new List<CiChannelDefineViolation>();
            foreach (string filePath in Directory.EnumerateFiles(fullRoot, "*.cs", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string relativePath = NormalizeRelativePath(Path.GetRelativePath(fullRoot, filePath));
                if (allowed.Contains(relativePath))
                    continue;

                string[] lines = File.ReadAllLines(filePath);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i];
                    Match directiveMatch = PreprocessorDirectiveRegex.Match(line);
                    if (!directiveMatch.Success)
                        continue;

                    string expr = StripLineComment(directiveMatch.Groups["expr"].Value);
                    foreach (Match idMatch in IdentifierRegex.Matches(expr))
                    {
                        string symbol = idMatch.Value;
                        if (forbidden.Contains(symbol))
                        {
                            violations.Add(new CiChannelDefineViolation(
                                relativePath,
                                i + 1,
                                symbol,
                                line.Trim()));
                        }
                    }
                }
            }

            return violations;
        }

        private static string NormalizeRelativePath(string path)
        {
            return path.Replace('\\', '/').Trim().TrimStart('/');
        }

        private static string StripLineComment(string expr)
        {
            int idx = expr.IndexOf("//", StringComparison.Ordinal);
            return idx >= 0 ? expr.Substring(0, idx) : expr;
        }
    }
}
