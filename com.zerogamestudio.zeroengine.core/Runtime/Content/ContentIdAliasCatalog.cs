using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace ZeroEngine.Core.Content
{
    public enum ContentIdAliasDisposition
    {
        Redirect = 0,
        Tombstone = 1
    }

    /// <summary>
    /// Immutable authoring-neutral alias definition. Generated configuration DTOs can map
    /// directly into this type without introducing a runtime dependency on the generator.
    /// </summary>
    public sealed class ContentIdAliasDefinition
    {
        public string Domain { get; }
        public string Kind { get; }
        public string LegacyId { get; }
        public string CanonicalDomain { get; }
        public string CanonicalKind { get; }
        public string CanonicalId { get; }
        public ContentIdAliasDisposition Disposition { get; }

        public ContentIdAliasDefinition(
            string domain,
            string kind,
            string legacyId,
            string canonicalId,
            ContentIdAliasDisposition disposition)
            : this(
                domain,
                kind,
                legacyId,
                disposition == ContentIdAliasDisposition.Redirect ? domain : null,
                disposition == ContentIdAliasDisposition.Redirect ? kind : null,
                canonicalId,
                disposition)
        {
        }

        public ContentIdAliasDefinition(
            string domain,
            string kind,
            string legacyId,
            string canonicalDomain,
            string canonicalKind,
            string canonicalId,
            ContentIdAliasDisposition disposition)
        {
            if (disposition != ContentIdAliasDisposition.Redirect
                && disposition != ContentIdAliasDisposition.Tombstone)
            {
                throw new ArgumentOutOfRangeException(nameof(disposition), disposition, "Unknown alias disposition.");
            }

            Domain = ContentIdAliasValidation.RequireTypePart(domain, nameof(domain));
            Kind = ContentIdAliasValidation.RequireTypePart(kind, nameof(kind));
            LegacyId = ContentIdAliasValidation.RequireLegacyId(legacyId, nameof(legacyId));
            Disposition = disposition;

            if (disposition == ContentIdAliasDisposition.Tombstone)
            {
                if (!string.IsNullOrEmpty(canonicalDomain)
                    || !string.IsNullOrEmpty(canonicalKind)
                    || !string.IsNullOrEmpty(canonicalId))
                {
                    throw new ArgumentException("A tombstone must not declare a canonical identity.");
                }

                CanonicalDomain = null;
                CanonicalKind = null;
                CanonicalId = null;
                return;
            }

            CanonicalDomain = ContentIdAliasValidation.RequireTypePart(canonicalDomain, nameof(canonicalDomain));
            CanonicalKind = ContentIdAliasValidation.RequireTypePart(canonicalKind, nameof(canonicalKind));
            CanonicalId = ContentIdAliasValidation.RequireCanonicalId(canonicalId, nameof(canonicalId));

            if (!string.Equals(Domain, CanonicalDomain, StringComparison.Ordinal)
                || !string.Equals(Kind, CanonicalKind, StringComparison.Ordinal))
            {
                throw new ArgumentException("A content ID redirect cannot cross its domain or kind boundary.");
            }

            if (string.Equals(LegacyId, CanonicalId, StringComparison.Ordinal))
            {
                throw new ArgumentException("A legacy identity cannot also be its own canonical identity.");
            }
        }

        public static ContentIdAliasDefinition Redirect(
            string domain,
            string kind,
            string legacyId,
            string canonicalId)
        {
            return new ContentIdAliasDefinition(
                domain,
                kind,
                legacyId,
                canonicalId,
                ContentIdAliasDisposition.Redirect);
        }

        public static ContentIdAliasDefinition Tombstone(string domain, string kind, string legacyId)
        {
            return new ContentIdAliasDefinition(
                domain,
                kind,
                legacyId,
                null,
                ContentIdAliasDisposition.Tombstone);
        }
    }

    public sealed class ContentIdAliasCatalog
    {
        private readonly Dictionary<ContentIdLookupKey, ContentIdAliasDefinition> _aliasesByLegacy;
        private readonly Dictionary<ContentIdLookupKey, ContentIdAliasDefinition> _aliasesByLegacyIgnoreCase;
        private readonly ReadOnlyCollection<ContentIdAliasDefinition> _entries;

        public ContentIdAliasCatalog(IEnumerable<ContentIdAliasDefinition> definitions)
        {
            if (definitions == null)
            {
                throw new ArgumentNullException(nameof(definitions));
            }

            var materialized = new List<ContentIdAliasDefinition>();
            foreach (var definition in definitions)
            {
                if (definition == null)
                {
                    throw new ArgumentException("Alias definitions must not contain null entries.", nameof(definitions));
                }

                materialized.Add(definition);
            }

            _aliasesByLegacy = new Dictionary<ContentIdLookupKey, ContentIdAliasDefinition>(
                ContentIdLookupKeyComparer.Ordinal);
            _aliasesByLegacyIgnoreCase = new Dictionary<ContentIdLookupKey, ContentIdAliasDefinition>(
                ContentIdLookupKeyComparer.OrdinalIgnoreCase);
            ValidateAndIndex(materialized);

            materialized.Sort(ContentIdAliasDefinitionComparer.Instance);
            _entries = materialized.AsReadOnly();
        }

        public IReadOnlyList<ContentIdAliasDefinition> Entries => _entries;

        public int Count => _entries.Count;

        internal bool TryGetAlias(
            string domain,
            string kind,
            string contentId,
            out ContentIdAliasDefinition definition)
        {
            return _aliasesByLegacy.TryGetValue(
                new ContentIdLookupKey(domain, kind, contentId),
                out definition);
        }

        internal bool HasLegacyCaseVariant(string domain, string kind, string contentId)
        {
            var key = new ContentIdLookupKey(domain, kind, contentId);
            return !_aliasesByLegacy.ContainsKey(key) && _aliasesByLegacyIgnoreCase.ContainsKey(key);
        }

        private void ValidateAndIndex(IReadOnlyList<ContentIdAliasDefinition> definitions)
        {
            var caseFoldedIdentities = new Dictionary<ContentIdLookupKey, ContentIdLookupKey>(
                ContentIdLookupKeyComparer.OrdinalIgnoreCase);
            var canonicalIdentities = new HashSet<ContentIdLookupKey>(ContentIdLookupKeyComparer.Ordinal);

            for (var i = 0; i < definitions.Count; i++)
            {
                var definition = definitions[i];
                var legacy = new ContentIdLookupKey(definition.Domain, definition.Kind, definition.LegacyId);

                if (_aliasesByLegacy.ContainsKey(legacy))
                {
                    throw new ArgumentException(
                        $"Duplicate legacy content identity '{legacy}'.",
                        nameof(definitions));
                }

                RejectCaseVariant(caseFoldedIdentities, legacy, definitions);
                _aliasesByLegacy.Add(legacy, definition);
                _aliasesByLegacyIgnoreCase.Add(legacy, definition);

                if (definition.Disposition != ContentIdAliasDisposition.Redirect)
                {
                    continue;
                }

                var canonical = new ContentIdLookupKey(
                    definition.CanonicalDomain,
                    definition.CanonicalKind,
                    definition.CanonicalId);
                RejectCaseVariant(caseFoldedIdentities, canonical, definitions);
                canonicalIdentities.Add(canonical);
            }

            foreach (var legacy in _aliasesByLegacy.Keys)
            {
                if (canonicalIdentities.Contains(legacy))
                {
                    throw new ArgumentException(
                        $"Content identity '{legacy}' is both legacy and canonical. Alias chains and cycles are not supported.",
                        nameof(definitions));
                }
            }
        }

        private static void RejectCaseVariant(
            IDictionary<ContentIdLookupKey, ContentIdLookupKey> caseFoldedIdentities,
            ContentIdLookupKey candidate,
            IReadOnlyList<ContentIdAliasDefinition> definitions)
        {
            if (caseFoldedIdentities.TryGetValue(candidate, out var existing))
            {
                if (!ContentIdLookupKeyComparer.Ordinal.Equals(existing, candidate))
                {
                    throw new ArgumentException(
                        $"Content identities '{existing}' and '{candidate}' differ only by case.",
                        nameof(definitions));
                }

                return;
            }

            caseFoldedIdentities.Add(candidate, candidate);
        }

        private sealed class ContentIdAliasDefinitionComparer : IComparer<ContentIdAliasDefinition>
        {
            public static readonly ContentIdAliasDefinitionComparer Instance = new();

            public int Compare(ContentIdAliasDefinition left, ContentIdAliasDefinition right)
            {
                var result = StringComparer.Ordinal.Compare(left.Domain, right.Domain);
                if (result != 0)
                {
                    return result;
                }

                result = StringComparer.Ordinal.Compare(left.Kind, right.Kind);
                if (result != 0)
                {
                    return result;
                }

                result = StringComparer.Ordinal.Compare(left.LegacyId, right.LegacyId);
                if (result != 0)
                {
                    return result;
                }

                result = left.Disposition.CompareTo(right.Disposition);
                if (result != 0)
                {
                    return result;
                }

                return StringComparer.Ordinal.Compare(left.CanonicalId, right.CanonicalId);
            }
        }
    }

    internal readonly struct ContentIdLookupKey
    {
        public ContentIdLookupKey(string domain, string kind, string contentId)
        {
            Domain = domain;
            Kind = kind;
            ContentId = contentId;
        }

        public string Domain { get; }
        public string Kind { get; }
        public string ContentId { get; }

        public override string ToString()
        {
            return $"{Domain}/{Kind}:{ContentId}";
        }
    }

    internal sealed class ContentIdLookupKeyComparer : IEqualityComparer<ContentIdLookupKey>
    {
        public static readonly ContentIdLookupKeyComparer Ordinal = new(StringComparer.Ordinal);
        public static readonly ContentIdLookupKeyComparer OrdinalIgnoreCase = new(StringComparer.OrdinalIgnoreCase);

        private readonly StringComparer _stringComparer;

        private ContentIdLookupKeyComparer(StringComparer stringComparer)
        {
            _stringComparer = stringComparer;
        }

        public bool Equals(ContentIdLookupKey left, ContentIdLookupKey right)
        {
            return _stringComparer.Equals(left.Domain, right.Domain)
                   && _stringComparer.Equals(left.Kind, right.Kind)
                   && _stringComparer.Equals(left.ContentId, right.ContentId);
        }

        public int GetHashCode(ContentIdLookupKey value)
        {
            unchecked
            {
                var hashCode = _stringComparer.GetHashCode(value.Domain);
                hashCode = (hashCode * 397) ^ _stringComparer.GetHashCode(value.Kind);
                hashCode = (hashCode * 397) ^ _stringComparer.GetHashCode(value.ContentId);
                return hashCode;
            }
        }
    }

    internal static class ContentIdAliasValidation
    {
        public static string RequireTypePart(string value, string parameterName)
        {
            return RequireExactNonEmpty(value, parameterName, "Content ID domain and kind");
        }

        public static string RequireLegacyId(string value, string parameterName)
        {
            return RequireExactNonEmpty(value, parameterName, "Legacy content ID");
        }

        public static string RequireCanonicalId(string value, string parameterName)
        {
            var validated = RequireExactNonEmpty(value, parameterName, "Canonical content ID");
            if (!StableContentIdPolicy.IsValid(validated))
            {
                throw new ArgumentException(
                    $"Canonical content ID '{validated}' does not satisfy the stable content ID policy.",
                    parameterName);
            }

            return validated;
        }

        private static string RequireExactNonEmpty(string value, string parameterName, string label)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException($"{label} must not be empty after trimming.", parameterName);
            }

            if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
            {
                throw new ArgumentException($"{label} must not contain leading or trailing whitespace.", parameterName);
            }

            return value;
        }
    }
}
