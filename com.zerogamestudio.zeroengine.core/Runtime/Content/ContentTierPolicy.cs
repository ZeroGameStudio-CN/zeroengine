using System;

namespace ZeroEngine.Core.Content
{
    public enum ContentTier
    {
        Unknown = 0,
        Production = 1,
        Prototype = 2,
        Test = 3
    }

    public enum ContentBuildSurface
    {
        Unknown = 0,
        Release = 1,
        PublicDemo = 2,
        Development = 3,
        Automation = 4
    }

    public static class ContentTierPolicy
    {
        public static ContentTier Parse(string value)
        {
            if (!TryParse(value, out ContentTier tier))
            {
                throw new ArgumentException(
                    "Content tier must be exactly Production, Prototype, or Test.",
                    nameof(value));
            }

            return tier;
        }

        public static bool TryParse(string value, out ContentTier tier)
        {
            switch (value)
            {
                case "Production":
                    tier = ContentTier.Production;
                    return true;
                case "Prototype":
                    tier = ContentTier.Prototype;
                    return true;
                case "Test":
                    tier = ContentTier.Test;
                    return true;
                default:
                    tier = ContentTier.Unknown;
                    return false;
            }
        }

        public static bool IsIncluded(ContentBuildSurface surface, ContentTier tier)
        {
            EnsureKnownSurface(surface);
            EnsureKnownTier(tier);

            switch (surface)
            {
                case ContentBuildSurface.Release:
                case ContentBuildSurface.PublicDemo:
                    return tier == ContentTier.Production;
                case ContentBuildSurface.Development:
                    return tier == ContentTier.Production || tier == ContentTier.Prototype;
                case ContentBuildSurface.Automation:
                    return true;
                default:
                    throw new ArgumentOutOfRangeException(nameof(surface), surface, null);
            }
        }

        public static bool CanReference(ContentTier ownerTier, ContentTier dependencyTier)
        {
            EnsureKnownTier(ownerTier);
            EnsureKnownTier(dependencyTier);
            return dependencyTier <= ownerTier;
        }

        public static void EnsureIncluded(ContentBuildSurface surface, ContentTier tier, string contentId)
        {
            string requiredContentId = RequiredContentId(contentId);
            if (IsIncluded(surface, tier))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Content '{requiredContentId}' with tier {tier} is not allowed on {surface}.");
        }

        public static void EnsureReferenceAllowed(
            string ownerId,
            ContentTier ownerTier,
            string dependencyId,
            ContentTier dependencyTier)
        {
            string requiredOwnerId = RequiredContentId(ownerId);
            string requiredDependencyId = RequiredContentId(dependencyId);
            if (CanReference(ownerTier, dependencyTier))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Content '{requiredOwnerId}' ({ownerTier}) cannot reference " +
                $"'{requiredDependencyId}' ({dependencyTier}).");
        }

        private static void EnsureKnownTier(ContentTier tier)
        {
            if (tier != ContentTier.Production &&
                tier != ContentTier.Prototype &&
                tier != ContentTier.Test)
            {
                throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unknown content tier is forbidden.");
            }
        }

        private static void EnsureKnownSurface(ContentBuildSurface surface)
        {
            if (surface != ContentBuildSurface.Release &&
                surface != ContentBuildSurface.PublicDemo &&
                surface != ContentBuildSurface.Development &&
                surface != ContentBuildSurface.Automation)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(surface),
                    surface,
                    "Unknown build surface is forbidden.");
            }
        }

        private static string RequiredContentId(string contentId)
        {
            if (string.IsNullOrWhiteSpace(contentId) || !StableContentIdPolicy.IsValid(contentId))
            {
                throw new ArgumentException("A valid stable content ID is required.", nameof(contentId));
            }

            return contentId;
        }
    }
}
