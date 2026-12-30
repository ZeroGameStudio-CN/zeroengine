using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using ZeroEngine.Core.Content;

namespace ZeroEngine.Build
{
    /// <summary>
    /// Canonical lowercase edition identifiers embedded into build distribution metadata.
    /// Projects may define additional custom edition identifiers using safe single-segment tokens.
    /// </summary>
    public static class BuildEditionIds
    {
        public const string Full = "full";
        public const string PublicDemo = "public_demo";
        public const string OfflineDemo = "offline_demo";
        public const string InternalPreview = "internal_preview";

        private static readonly Regex TokenPattern =
            new Regex("^[a-z0-9]+(?:[-_][a-z0-9]+)*$", RegexOptions.CultureInvariant);

        public static bool IsValid(string value)
        {
            return !string.IsNullOrWhiteSpace(value)
                && value.Length <= 64
                && TokenPattern.IsMatch(value);
        }

        public static string Normalize(string raw, string fallback = Full)
        {
            string safeFallback = IsValid(fallback) ? fallback : Full;
            if (string.IsNullOrWhiteSpace(raw))
                return safeFallback;

            string normalized = raw.Trim().ToLowerInvariant();
            switch (normalized)
            {
                case "publicdemo":
                    return PublicDemo;
                case "offlinedemo":
                    return OfflineDemo;
                case "internalpreview":
                    return InternalPreview;
                default:
                    return IsValid(normalized) ? normalized : safeFallback;
            }
        }
    }

    /// <summary>
    /// Immutable description of a build's edition slice, unifying build surface (<see cref="ContentBuildSurface"/>),
    /// optional isolated storage namespace, experience profile override, content-pack allowlist, and storefront CTA.
    /// Fails closed whenever optional isolation or pack-restriction fields are malformed.
    /// </summary>
    public sealed class BuildEditionProfile
    {
        private static readonly HashSet<string> EmptyPackSet =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static readonly BuildEditionProfile DefaultFull = new BuildEditionProfile(
            editionId: BuildEditionIds.Full,
            buildSurface: ContentBuildSurface.Release);

        private readonly HashSet<string> allowedContentPacks;

        public string EditionId { get; }

        public ContentBuildSurface BuildSurface { get; }

        public string ProfileId { get; }

        public string ExperienceProfileAddress { get; }

        public string StorageNamespace { get; }

        public bool HasInvalidStorageNamespace { get; }

        public bool HasInvalidExperienceProfileAddress { get; }

        public bool RestrictContentPacks { get; }

        public IReadOnlyCollection<string> AllowedContentPacks => allowedContentPacks;

        public string StorefrontTarget { get; }

        public bool HasStorageIsolation =>
            !string.IsNullOrEmpty(StorageNamespace) || HasInvalidStorageNamespace;

        public bool IsStorageIsolationValid => !HasInvalidStorageNamespace;

        public bool IsValid => !HasInvalidStorageNamespace && !HasInvalidExperienceProfileAddress;

        public bool IsDemoEdition =>
            BuildSurface == ContentBuildSurface.PublicDemo
            || string.Equals(EditionId, BuildEditionIds.PublicDemo, StringComparison.OrdinalIgnoreCase)
            || string.Equals(EditionId, BuildEditionIds.OfflineDemo, StringComparison.OrdinalIgnoreCase);

        public bool IsFullEdition =>
            string.Equals(EditionId, BuildEditionIds.Full, StringComparison.OrdinalIgnoreCase)
            && BuildSurface == ContentBuildSurface.Release
            && !HasStorageIsolation
            && !RestrictContentPacks
            && allowedContentPacks.Count == 0;

        public BuildEditionProfile(
            string editionId = BuildEditionIds.Full,
            ContentBuildSurface buildSurface = ContentBuildSurface.Unknown,
            string profileId = null,
            string experienceProfileAddress = null,
            string storageNamespace = null,
            IEnumerable<string> allowedContentPacks = null,
            bool restrictContentPacks = false,
            string storefrontTarget = null)
        {
            EditionId = BuildEditionIds.Normalize(editionId, BuildEditionIds.Full);
            BuildSurface = ResolveBuildSurface(buildSurface, EditionId);

            string trimmedProfileId = string.IsNullOrWhiteSpace(profileId) ? string.Empty : profileId.Trim();
            ProfileId = StableContentIdPolicy.IsValid(trimmedProfileId) ? trimmedProfileId : string.Empty;

            if (string.IsNullOrWhiteSpace(experienceProfileAddress))
            {
                ExperienceProfileAddress = string.Empty;
                HasInvalidExperienceProfileAddress = false;
            }
            else if (IsSafeAddress(experienceProfileAddress))
            {
                ExperienceProfileAddress = experienceProfileAddress.Trim();
                HasInvalidExperienceProfileAddress = false;
            }
            else
            {
                ExperienceProfileAddress = string.Empty;
                HasInvalidExperienceProfileAddress = true;
            }

            if (string.IsNullOrWhiteSpace(storageNamespace))
            {
                StorageNamespace = string.Empty;
                HasInvalidStorageNamespace = false;
            }
            else
            {
                string trimmedNamespace = storageNamespace.Trim();
                if (BuildStorageIsolation.IsValidStorageNamespace(trimmedNamespace))
                {
                    StorageNamespace = trimmedNamespace;
                    HasInvalidStorageNamespace = false;
                }
                else
                {
                    StorageNamespace = string.Empty;
                    HasInvalidStorageNamespace = true;
                }
            }

            HashSet<string> packSet = null;
            if (allowedContentPacks != null)
            {
                foreach (string rawPack in allowedContentPacks)
                {
                    if (string.IsNullOrWhiteSpace(rawPack))
                        continue;
                    packSet ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    packSet.Add(rawPack.Trim());
                }
            }

            this.allowedContentPacks = packSet ?? EmptyPackSet;
            RestrictContentPacks = restrictContentPacks || this.allowedContentPacks.Count > 0;
            StorefrontTarget = string.IsNullOrWhiteSpace(storefrontTarget) ? string.Empty : storefrontTarget.Trim();
        }

        public bool IsContentTierAllowed(ContentTier tier)
        {
            return ContentTierPolicy.IsIncluded(BuildSurface, tier);
        }

        public bool IsContentPackAllowed(string contentPackId)
        {
            if (string.IsNullOrWhiteSpace(contentPackId))
                return false;
            if (!RestrictContentPacks)
                return true;
            return allowedContentPacks.Contains(contentPackId.Trim());
        }

        public string ResolveExperienceProfileAddress(string defaultAddress)
        {
            if (HasInvalidExperienceProfileAddress)
            {
                throw new InvalidOperationException(
                    "Build edition specifies an invalid experienceProfileAddress; falling back to default content is forbidden.");
            }

            return !string.IsNullOrEmpty(ExperienceProfileAddress) ? ExperienceProfileAddress : defaultAddress;
        }

        public static BuildEditionProfile InferFromChannel(string canonicalChannel)
        {
            if (string.Equals(canonicalChannel, BuildDistributionChannels.OfflineDemo, StringComparison.OrdinalIgnoreCase))
            {
                return new BuildEditionProfile(
                    editionId: BuildEditionIds.OfflineDemo,
                    buildSurface: ContentBuildSurface.PublicDemo);
            }

            return DefaultFull;
        }

        internal static ContentBuildSurface ParseSurface(string rawSurface, string normalizedEditionId)
        {
            if (string.IsNullOrWhiteSpace(rawSurface))
                return ResolveBuildSurface(ContentBuildSurface.Unknown, normalizedEditionId);

            switch (rawSurface.Trim().ToLowerInvariant())
            {
                case "release":
                    return ContentBuildSurface.Release;
                case "publicdemo":
                case "public_demo":
                    return ContentBuildSurface.PublicDemo;
                case "development":
                    return ContentBuildSurface.Development;
                case "automation":
                    return ContentBuildSurface.Automation;
                default:
                    // Unknown explicit surfaces fail closed to Release (Production-tier only).
                    return ContentBuildSurface.Release;
            }
        }

        private static ContentBuildSurface ResolveBuildSurface(ContentBuildSurface surface, string normalizedEditionId)
        {
            if (surface == ContentBuildSurface.Release
                || surface == ContentBuildSurface.PublicDemo
                || surface == ContentBuildSurface.Development
                || surface == ContentBuildSurface.Automation)
            {
                return surface;
            }

            if (string.Equals(normalizedEditionId, BuildEditionIds.PublicDemo, StringComparison.OrdinalIgnoreCase)
                || string.Equals(normalizedEditionId, BuildEditionIds.OfflineDemo, StringComparison.OrdinalIgnoreCase))
            {
                return ContentBuildSurface.PublicDemo;
            }

            return ContentBuildSurface.Release;
        }

        public static bool IsSafeAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
                return false;

            string trimmed = address.Trim();
            if (trimmed.Length > 256)
                return false;
            if (trimmed.Contains(".."))
                return false;
            if (trimmed.IndexOfAny(new[] { '\\', ':', '\r', '\n' }) >= 0)
                return false;
            if (trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.EndsWith("/", StringComparison.Ordinal))
                return false;
            return true;
        }
    }
}
