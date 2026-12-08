using System;
using System.Collections.Generic;

namespace ZeroEngine.Builds
{
    /// <summary>Resolves a project's group bindings and the tags authored directly on one source.</summary>
    public sealed class BuildTagResolver
    {
        private readonly BuildTagCatalog catalog;
        private readonly Dictionary<string, List<string>> tagsByGroup = new(StringComparer.Ordinal);

        public BuildTagResolver(BuildTagCatalog catalog, IEnumerable<(string GroupKey, string TagId)> bindings)
        {
            this.catalog = catalog;
            if (catalog == null || bindings == null) return;

            foreach (var binding in bindings)
            {
                if (string.IsNullOrWhiteSpace(binding.GroupKey) || !catalog.TryResolve(binding.TagId, out var tag))
                    continue;

                string key = binding.GroupKey.Trim();
                if (!tagsByGroup.TryGetValue(key, out var tags))
                    tagsByGroup.Add(key, tags = new List<string>());

                // TryResolve gives equivalent tags the same catalog spelling.
                if (!tags.Contains(tag))
                    tags.Add(tag);
            }
        }

        public bool HasBindings => tagsByGroup.Count != 0;

        /// <summary>
        /// Returns unique tags in direct-tag then group order. The optional callback reports each
        /// distinct tag origin. A null group key identifies a directly authored tag.
        /// </summary>
        public IReadOnlyList<string> Resolve(IReadOnlyList<string> directTags, IEnumerable<string> groupKeys,
            Action<string, string> onOrigin = null)
        {
            if ((directTags == null || directTags.Count == 0) && (!HasBindings || groupKeys == null))
                return Array.Empty<string>();

            var result = new List<string>();
            var seenTags = new HashSet<string>(BuildTagCatalog.Comparer);
            if (directTags != null)
            {
                foreach (string value in directTags)
                {
                    string tag = BuildTagCatalog.Normalize(value);
                    if (tag == null) continue;
                    if (catalog != null && catalog.TryResolve(tag, out var canonical))
                        tag = canonical;
                    if (!seenTags.Add(tag)) continue;
                    result.Add(tag);
                    onOrigin?.Invoke(tag, null);
                }
            }

            if (HasBindings && groupKeys != null)
            {
                var visitedGroups = new HashSet<string>(StringComparer.Ordinal);
                foreach (string value in groupKeys)
                {
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    string key = value.Trim();
                    if (!tagsByGroup.TryGetValue(key, out var tags) || !visitedGroups.Add(key)) continue;

                    foreach (string tag in tags)
                    {
                        if (seenTags.Add(tag))
                            result.Add(tag);
                        onOrigin?.Invoke(tag, key);
                    }
                }
            }

            return result.Count == 0 ? Array.Empty<string>() : result;
        }
    }
}
