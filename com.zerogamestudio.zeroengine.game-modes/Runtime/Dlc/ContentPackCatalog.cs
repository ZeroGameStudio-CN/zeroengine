using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using UnityEngine;

#nullable enable

namespace ZeroEngine.Dlc
{
    [CreateAssetMenu(menuName = "ZeroEngine/DLC/Content Pack Catalog", fileName = "ContentPackCatalog")]
    public sealed class ContentPackCatalog : ScriptableObject
    {
        [SerializeField] private List<ContentPackDefinition> _contentPacks = new();

        private Dictionary<string, ContentPackDefinition>? _packIndex;
        private Dictionary<string, ContentPackDefinition>? _assetOwnerIndex;
        private int _indexedCount = -1;

        public IReadOnlyList<ContentPackDefinition> ContentPacks => _contentPacks;

        public void InvalidateIndex()
        {
            _packIndex = null;
            _assetOwnerIndex = null;
            _indexedCount = -1;
        }

        public bool TryGetContentPack(string? contentPackId, [NotNullWhen(true)] out ContentPackDefinition? definition)
        {
            definition = null;
            if (string.IsNullOrWhiteSpace(contentPackId))
                return false;

            EnsureIndex();
            return _packIndex!.TryGetValue(contentPackId.Trim(), out definition);
        }

        public bool TryGetOwnerPackForAsset(string? assetId, [NotNullWhen(true)] out ContentPackDefinition? definition)
        {
            definition = null;
            if (string.IsNullOrWhiteSpace(assetId))
                return false;

            EnsureIndex();
            return _assetOwnerIndex!.TryGetValue(assetId.Trim(), out definition);
        }

        public static ContentPackCatalog CreateInMemory(IEnumerable<ContentPackDefinition>? definitions)
        {
            var catalog = CreateInstance<ContentPackCatalog>();
            catalog._contentPacks = definitions == null
                ? new List<ContentPackDefinition>()
                : new List<ContentPackDefinition>(definitions);
            catalog.InvalidateIndex();
            return catalog;
        }

        private void OnEnable() => InvalidateIndex();

        private void EnsureIndex()
        {
            if (_packIndex != null && _assetOwnerIndex != null && _indexedCount == _contentPacks.Count)
                return;

            var packs = new Dictionary<string, ContentPackDefinition>(StringComparer.Ordinal);
            var assets = new Dictionary<string, ContentPackDefinition>(StringComparer.Ordinal);

            foreach (var contentPack in _contentPacks)
            {
                if (contentPack == null || string.IsNullOrWhiteSpace(contentPack.ContentPackId))
                    continue;

                string id = contentPack.ContentPackId.Trim();
                if (!packs.ContainsKey(id))
                    packs.Add(id, contentPack);

                foreach (var assetId in contentPack.OwnedAssetIds)
                {
                    if (!string.IsNullOrWhiteSpace(assetId) && !assets.ContainsKey(assetId.Trim()))
                        assets.Add(assetId.Trim(), contentPack);
                }
            }

            _packIndex = packs;
            _assetOwnerIndex = assets;
            _indexedCount = _contentPacks.Count;
        }
    }
}
