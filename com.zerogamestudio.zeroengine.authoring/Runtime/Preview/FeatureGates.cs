using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ZeroEngine.Preview.Tests.Editor")]

namespace ZeroEngine.Preview
{
    /// <summary>
    /// Lifecycle stage of a trunk-based feature gate.
    /// Any non-Released stage stays strictly off in Release Player builds.
    /// </summary>
    public enum FeatureReleaseStage
    {
        /// <summary>Actively developed in trunk slices; always off in Release Player, opt-in in Editor preview.</summary>
        InDevelopment = 0,

        /// <summary>Implementation ready on trunk behind a dark-launch gate; off by default until explicitly promoted.</summary>
        DisabledByDefault = 1,

        /// <summary>Explicitly promoted for production availability; retained until temporary gate hooks are removed.</summary>
        Released = 2
    }

    /// <summary>
    /// Immutable contract declaring one feature gate, its release stage, isolated development asset roots and adoption boundaries.
    /// </summary>
    public sealed class FeatureGateDescriptor
    {
        public string Id { get; }
        public string Title { get; }
        public string Group { get; }
        public FeatureReleaseStage Stage { get; }
        public string Summary { get; }
        public string Entrance { get; }
        public string ProductionBinding { get; }
        public IReadOnlyList<string> DevelopmentAssetRoots { get; }
        public IReadOnlyList<string> PermanentPaths { get; }
        public IReadOnlyList<string> AdoptionChecks { get; }

        public bool ProductionEnabled => Stage == FeatureReleaseStage.Released;
        public bool RequiresAssetIsolation => Stage != FeatureReleaseStage.Released;

        public string StageLabel => Stage switch
        {
            FeatureReleaseStage.InDevelopment => "开发中（默认关闭）",
            FeatureReleaseStage.DisabledByDefault => "默认关闭（待发布决策）",
            FeatureReleaseStage.Released => "已发布（正式默认开启）",
            _ => "未知阶段"
        };

        public FeatureGateDescriptor(
            string id,
            string title,
            FeatureReleaseStage stage = FeatureReleaseStage.InDevelopment,
            string group = "开发中",
            string summary = "",
            string entrance = "",
            string productionBinding = "",
            IEnumerable<string> developmentAssetRoots = null,
            IEnumerable<string> permanentPaths = null,
            IEnumerable<string> adoptionChecks = null)
        {
            PreviewDefinition.ValidateId(id);
            if (!Enum.IsDefined(typeof(FeatureReleaseStage), stage))
                throw new ArgumentOutOfRangeException(nameof(stage));

            Id = id;
            Title = string.IsNullOrWhiteSpace(title) ? id : title.Trim();
            Group = string.IsNullOrWhiteSpace(group) ? DefaultGroup(stage) : group.Trim();
            Stage = stage;
            Summary = string.IsNullOrWhiteSpace(summary) ? DefaultSummary(stage) : summary.Trim();
            Entrance = entrance?.Trim() ?? string.Empty;
            ProductionBinding = productionBinding?.Trim() ?? string.Empty;
            DevelopmentAssetRoots = CopyNormalizedRoots(developmentAssetRoots);
            PermanentPaths = CopyStrings(permanentPaths);
            AdoptionChecks = CopyStrings(adoptionChecks);
        }

        public PreviewDefinition ToPreviewDefinition(PreviewMode mode = PreviewMode.Toggle)
        {
            return new PreviewDefinition(
                Id,
                Title,
                Group,
                Summary,
                Entrance,
                mode,
                ProductionBinding,
                PermanentPaths,
                DevelopmentAssetRoots,
                AdoptionChecks);
        }

        public bool Matches(FeatureGateDescriptor other)
        {
            if (other == null) return false;
            return string.Equals(Id, other.Id, StringComparison.Ordinal)
                && string.Equals(Title, other.Title, StringComparison.Ordinal)
                && string.Equals(Group, other.Group, StringComparison.Ordinal)
                && Stage == other.Stage
                && string.Equals(Summary, other.Summary, StringComparison.Ordinal)
                && string.Equals(Entrance, other.Entrance, StringComparison.Ordinal)
                && string.Equals(ProductionBinding, other.ProductionBinding, StringComparison.Ordinal)
                && DevelopmentAssetRoots.SequenceEqual(other.DevelopmentAssetRoots, StringComparer.Ordinal)
                && PermanentPaths.SequenceEqual(other.PermanentPaths, StringComparer.Ordinal)
                && AdoptionChecks.SequenceEqual(other.AdoptionChecks, StringComparer.Ordinal);
        }

        public static string NormalizeRelativePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return string.Empty;
            string normalized = path.Trim().Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
                normalized = normalized.Substring(2);
            return normalized.TrimEnd('/');
        }

        public static bool IsValidDevelopmentAssetRoot(string root, out string normalized, out string reason)
        {
            normalized = NormalizeRelativePath(root);
            if (string.IsNullOrEmpty(normalized))
            {
                reason = "Development asset root cannot be empty.";
                return false;
            }
            if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.Contains(':'))
            {
                reason = "Development asset root must be a project-relative path: " + normalized;
                return false;
            }
            if (normalized.IndexOfAny(new[] { '*', '?', '<', '>', '|', '"' }) >= 0)
            {
                reason = "Development asset root cannot contain wildcard or invalid characters: " + normalized;
                return false;
            }

            string[] segments = normalized.Split('/');
            if (segments.Any(s => string.IsNullOrEmpty(s) || s == "." || s == ".."))
            {
                reason = "Development asset root cannot contain empty or traversal segments: " + normalized;
                return false;
            }
            if (segments.Length < 2)
            {
                reason = "Development asset root must target a dedicated subfolder, never a top-level root: " + normalized;
                return false;
            }
            if (!string.Equals(segments[0], "Assets", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(segments[0], "Packages", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Development asset root must start with Assets/ or Packages/: " + normalized;
                return false;
            }

            reason = null;
            return true;
        }

        private static string DefaultGroup(FeatureReleaseStage stage) => stage switch
        {
            FeatureReleaseStage.Released => "正式版",
            FeatureReleaseStage.DisabledByDefault => "待发布",
            _ => "开发中"
        };

        private static string DefaultSummary(FeatureReleaseStage stage) => stage switch
        {
            FeatureReleaseStage.Released => "已正式启用；临时预览入口可按采用清单逐步收口。",
            FeatureReleaseStage.DisabledByDefault => "默认关闭；仅在开发预览会话中显式开启，正式构建保持关闭。",
            _ => "阶段开发中且默认关闭；正式构建硬锁定关闭，未发布资源保持隔离。"
        };

        private static IReadOnlyList<string> CopyStrings(IEnumerable<string> values)
        {
            return Array.AsReadOnly((values ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray());
        }

        private static IReadOnlyList<string> CopyNormalizedRoots(IEnumerable<string> values)
        {
            var roots = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in values ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                if (!IsValidDevelopmentAssetRoot(raw, out string normalized, out string reason))
                    throw new ArgumentException(reason, nameof(values));
                if (seen.Add(normalized)) roots.Add(normalized);
            }
            return Array.AsReadOnly(roots.ToArray());
        }
    }

    /// <summary>
    /// Declarative feature gate attached directly to a feature's own type or static member,
    /// avoiding merge conflicts on a shared central registry file during concurrent trunk development.
    /// </summary>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Field, AllowMultiple = true, Inherited = false)]
    public sealed class FeatureGateAttribute : Attribute
    {
        public string Id { get; }
        public string Title { get; }
        public FeatureReleaseStage Stage { get; }
        public string Group { get; set; }
        public string Summary { get; set; }
        public string Entrance { get; set; }
        public string ProductionBinding { get; set; }
        public string[] DevelopmentAssetRoots { get; set; }
        public string[] PermanentPaths { get; set; }
        public string[] AdoptionChecks { get; set; }

        public FeatureGateAttribute(string id, string title, FeatureReleaseStage stage = FeatureReleaseStage.InDevelopment)
        {
            PreviewDefinition.ValidateId(id);
            if (!Enum.IsDefined(typeof(FeatureReleaseStage), stage))
                throw new ArgumentOutOfRangeException(nameof(stage));

            Id = id;
            Title = title ?? id;
            Stage = stage;
        }

        public FeatureGateDescriptor ToDescriptor()
        {
            return new FeatureGateDescriptor(
                Id,
                Title,
                Stage,
                Group,
                Summary,
                Entrance,
                ProductionBinding,
                DevelopmentAssetRoots,
                PermanentPaths,
                AdoptionChecks);
        }
    }

    /// <summary>
    /// Optional modular provider discovered by Editor tools without editing a shared central registry.
    /// </summary>
    public interface IFeatureGateProvider
    {
        IEnumerable<FeatureGateDescriptor> GetFeatureGates();
    }
}
