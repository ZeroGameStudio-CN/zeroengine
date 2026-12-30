using System;
using System.Collections.Generic;
using System.Linq;

namespace ZeroEngine.CI
{
    public sealed class CiEditionContentEntry
    {
        public string ContentId { get; }
        public string ContentTier { get; }
        public string ContentPackId { get; }

        public CiEditionContentEntry(string contentId, string contentTier, string contentPackId = null)
        {
            ContentId = contentId ?? string.Empty;
            ContentTier = contentTier ?? string.Empty;
            ContentPackId = contentPackId ?? string.Empty;
        }
    }

    public sealed class CiEditionContentViolation
    {
        public string ContentId { get; }
        public string Reason { get; }

        public CiEditionContentViolation(string contentId, string reason)
        {
            ContentId = contentId ?? string.Empty;
            Reason = reason ?? string.Empty;
        }
    }

    public sealed class CiEditionContentAuditReport
    {
        public string BuildSurface { get; }
        public IReadOnlyList<CiEditionContentViolation> Violations { get; }
        public bool Passed => Violations.Count == 0;

        public CiEditionContentAuditReport(string buildSurface, IReadOnlyList<CiEditionContentViolation> violations)
        {
            BuildSurface = buildSurface ?? string.Empty;
            Violations = violations ?? Array.Empty<CiEditionContentViolation>();
        }
    }

    /// <summary>
    /// Fail-closed pre-build validator enforcing <c>ContentTier</c> × <c>BuildSurface</c>
    /// and optional <c>AllowedContentPacks</c> allowlists before <c>BuildPipeline.BuildPlayer</c>.
    /// </summary>
    public static class CiEditionContentGuard
    {
        public static CiEditionContentAuditReport Evaluate(
            string buildSurface,
            IEnumerable<CiEditionContentEntry> entries,
            IEnumerable<string> allowedContentPacks = null,
            bool restrictContentPacks = false)
        {
            string normalizedSurface = CiBuildInfoAssetScope.NormalizeAndValidateBuildSurface(buildSurface, "full");
            HashSet<string> packAllowlist = allowedContentPacks == null
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(
                    allowedContentPacks.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()),
                    StringComparer.OrdinalIgnoreCase);

            bool enforcePacks = restrictContentPacks || packAllowlist.Count > 0;
            var violations = new List<CiEditionContentViolation>();

            if (entries != null)
            {
                foreach (CiEditionContentEntry entry in entries)
                {
                    if (entry == null)
                    {
                        violations.Add(new CiEditionContentViolation("<null>", "Content entry is null."));
                        continue;
                    }

                    string contentId = entry.ContentId.Trim();
                    if (string.IsNullOrEmpty(contentId))
                    {
                        violations.Add(new CiEditionContentViolation("<empty>", "ContentId cannot be empty."));
                        continue;
                    }

                    if (!TryNormalizeTier(entry.ContentTier, out string normalizedTier))
                    {
                        violations.Add(new CiEditionContentViolation(
                            contentId,
                            $"Unknown content tier '{entry.ContentTier}'; expected Production, Prototype, or Test."));
                        continue;
                    }

                    if (!IsTierIncluded(normalizedSurface, normalizedTier))
                    {
                        violations.Add(new CiEditionContentViolation(
                            contentId,
                            $"Content tier '{normalizedTier}' is forbidden on build surface '{normalizedSurface}'."));
                    }

                    if (enforcePacks)
                    {
                        string packId = entry.ContentPackId.Trim();
                        if (string.IsNullOrEmpty(packId) || !packAllowlist.Contains(packId))
                        {
                            violations.Add(new CiEditionContentViolation(
                                contentId,
                                $"ContentPack '{(string.IsNullOrEmpty(packId) ? "<unassigned>" : packId)}' is not permitted by this edition allowlist."));
                        }
                    }
                }
            }

            return new CiEditionContentAuditReport(normalizedSurface, violations);
        }

        private static bool TryNormalizeTier(string rawTier, out string normalized)
        {
            if (string.IsNullOrWhiteSpace(rawTier))
            {
                normalized = null;
                return false;
            }

            switch (rawTier.Trim())
            {
                case "Production":
                    normalized = "Production";
                    return true;
                case "Prototype":
                    normalized = "Prototype";
                    return true;
                case "Test":
                    normalized = "Test";
                    return true;
                default:
                    normalized = null;
                    return false;
            }
        }

        private static bool IsTierIncluded(string surface, string tier)
        {
            switch (surface)
            {
                case "Release":
                case "PublicDemo":
                    return tier == "Production";
                case "Development":
                    return tier == "Production" || tier == "Prototype";
                case "Automation":
                    return true;
                default:
                    return false;
            }
        }
    }
}
