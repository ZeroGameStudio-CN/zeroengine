using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace ZeroEngine.PlayerRouting.Editor
{
    public enum PlayerServicesIssueSeverity
    {
        Info = 0,
        Warning = 1,
        Error = 2
    }

    public sealed class PlayerServicesValidationIssue
    {
        public string Code { get; }
        public PlayerServicesIssueSeverity Severity { get; }
        public string Message { get; }
        public string AssetPath { get; }

        public PlayerServicesValidationIssue(
            string code,
            PlayerServicesIssueSeverity severity,
            string message,
            string assetPath = null)
        {
            Code = string.IsNullOrWhiteSpace(code) ? "validation_issue" : code.Trim();
            Severity = severity;
            Message = message ?? string.Empty;
            AssetPath = assetPath ?? string.Empty;
        }

        public override string ToString()
        {
            string suffix = string.IsNullOrEmpty(AssetPath) ? string.Empty : $" ({AssetPath})";
            return $"[{Severity.ToString().ToUpperInvariant()}] {Code}: {Message}{suffix}";
        }
    }

    public sealed class PlayerServicesValidationReport
    {
        private readonly List<PlayerServicesValidationIssue> issues = new List<PlayerServicesValidationIssue>();

        public IReadOnlyList<PlayerServicesValidationIssue> Issues => issues;
        public bool HasErrors => issues.Any(i => i.Severity == PlayerServicesIssueSeverity.Error);
        public int ErrorCount => issues.Count(i => i.Severity == PlayerServicesIssueSeverity.Error);
        public int WarningCount => issues.Count(i => i.Severity == PlayerServicesIssueSeverity.Warning);

        public void AddError(string code, string message, string assetPath = null)
            => issues.Add(new PlayerServicesValidationIssue(code, PlayerServicesIssueSeverity.Error, message, assetPath));

        public void AddWarning(string code, string message, string assetPath = null)
            => issues.Add(new PlayerServicesValidationIssue(code, PlayerServicesIssueSeverity.Warning, message, assetPath));

        public void AddInfo(string code, string message, string assetPath = null)
            => issues.Add(new PlayerServicesValidationIssue(code, PlayerServicesIssueSeverity.Info, message, assetPath));

        public bool HasErrorCode(string code)
            => issues.Any(i => i.Severity == PlayerServicesIssueSeverity.Error &&
                               string.Equals(i.Code, code, StringComparison.Ordinal));

        public string FormatSummary()
        {
            var sb = new StringBuilder();
            sb.Append($"ZeroEngine Player Services Validation: {ErrorCount} error(s), {WarningCount} warning(s).");
            foreach (var issue in issues)
            {
                sb.AppendLine();
                sb.Append("  - ").Append(issue);
            }
            return sb.ToString();
        }
    }
}
