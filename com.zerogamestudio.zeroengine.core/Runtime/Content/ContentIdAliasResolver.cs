using System;

namespace ZeroEngine.Core.Content
{
    public enum ContentIdResolutionStatus
    {
        Canonical = 0,
        Redirected = 1,
        Removed = 2
    }

    public readonly struct ContentIdResolution
    {
        internal ContentIdResolution(
            string domain,
            string kind,
            string requestedId,
            string canonicalId,
            ContentIdResolutionStatus status)
        {
            Domain = domain;
            Kind = kind;
            RequestedId = requestedId;
            CanonicalId = canonicalId;
            Status = status;
        }

        public string Domain { get; }
        public string Kind { get; }
        public string RequestedId { get; }
        public string CanonicalId { get; }
        public ContentIdResolutionStatus Status { get; }
        public bool IsRemoved => Status == ContentIdResolutionStatus.Removed;

        public bool TryGetCanonicalId(out string canonicalId)
        {
            canonicalId = CanonicalId;
            return !IsRemoved;
        }
    }

    public sealed class ContentIdAliasResolver
    {
        private readonly ContentIdAliasCatalog _catalog;

        public ContentIdAliasResolver(ContentIdAliasCatalog catalog)
        {
            _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        }

        public ContentIdResolution Resolve(string domain, string kind, string contentId)
        {
            var validatedDomain = ContentIdAliasValidation.RequireTypePart(domain, nameof(domain));
            var validatedKind = ContentIdAliasValidation.RequireTypePart(kind, nameof(kind));
            var validatedContentId = ContentIdAliasValidation.RequireLegacyId(contentId, nameof(contentId));

            if (_catalog.TryGetAlias(validatedDomain, validatedKind, validatedContentId, out var definition))
            {
                if (definition.Disposition == ContentIdAliasDisposition.Tombstone)
                {
                    return new ContentIdResolution(
                        validatedDomain,
                        validatedKind,
                        validatedContentId,
                        null,
                        ContentIdResolutionStatus.Removed);
                }

                return new ContentIdResolution(
                    validatedDomain,
                    validatedKind,
                    validatedContentId,
                    definition.CanonicalId,
                    ContentIdResolutionStatus.Redirected);
            }

            if (_catalog.HasLegacyCaseVariant(validatedDomain, validatedKind, validatedContentId))
            {
                throw new ArgumentException(
                    $"Content ID '{validatedContentId}' differs only by case from a registered legacy ID.",
                    nameof(contentId));
            }

            ContentIdAliasValidation.RequireCanonicalId(validatedContentId, nameof(contentId));
            return new ContentIdResolution(
                validatedDomain,
                validatedKind,
                validatedContentId,
                validatedContentId,
                ContentIdResolutionStatus.Canonical);
        }
    }
}
