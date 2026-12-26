using System;
using System.Collections.Generic;
using UnityEngine;

#nullable enable

namespace ZeroEngine.Dlc
{
    public enum ContentAccessRuleMode
    {
        AnyOf = 0,
        AllOf = 1
    }

    [Serializable]
    public sealed class ContentPackDefinition
    {
        [SerializeField] private string _contentPackId = string.Empty;
        [SerializeField] private bool _includedInBaseGame;
        [SerializeField] private string? _requiredDlcId;
        [SerializeField] private string _displayName = string.Empty;
        [SerializeField] private ContentAccessRuleMode _accessRuleMode = ContentAccessRuleMode.AnyOf;
        [SerializeField] private string[] _entitlementIds = Array.Empty<string>();
        [SerializeField] private string[] _ownedAssetIds = Array.Empty<string>();

        public ContentPackDefinition()
        {
        }

        public ContentPackDefinition(string contentPackId, bool includedInBaseGame, string? requiredDlcId, string displayName)
            : this(contentPackId, includedInBaseGame, requiredDlcId, displayName, ContentAccessRuleMode.AnyOf, null)
        {
        }

        public ContentPackDefinition(
            string contentPackId,
            bool includedInBaseGame,
            string? requiredDlcId,
            string displayName,
            ContentAccessRuleMode accessRuleMode,
            IEnumerable<string>? entitlementIds)
        {
            _contentPackId = contentPackId ?? string.Empty;
            _includedInBaseGame = includedInBaseGame;
            _requiredDlcId = requiredDlcId;
            _displayName = displayName ?? string.Empty;
            _accessRuleMode = accessRuleMode;
            _entitlementIds = NormalizeIds(entitlementIds);
            if (string.IsNullOrWhiteSpace(_requiredDlcId) && _entitlementIds.Length > 0)
            {
                _requiredDlcId = _entitlementIds[0];
            }
        }

        public string ContentPackId => _contentPackId;
        public bool IncludedInBaseGame => _includedInBaseGame;
        public string? RequiredDlcId => !string.IsNullOrWhiteSpace(_requiredDlcId)
            ? _requiredDlcId
            : (_entitlementIds is { Length: > 0 } ? _entitlementIds[0] : null);
        public string DisplayName => _displayName;
        public ContentAccessRuleMode AccessRuleMode => _accessRuleMode;
        public IReadOnlyList<string> EntitlementIds => GetEffectiveEntitlementIds();
        public IReadOnlyList<string> OwnedAssetIds => _ownedAssetIds ?? Array.Empty<string>();
        public bool RequiresDlc => !_includedInBaseGame && GetEffectiveEntitlementIds().Count > 0;

        public ContentPackDefinition WithOwnedAssets(params string[] assetIds)
        {
            _ownedAssetIds = NormalizeIds(assetIds);
            return this;
        }

        public IReadOnlyList<string> GetEffectiveEntitlementIds()
        {
            if (_entitlementIds is { Length: > 0 }) return _entitlementIds;
            return !string.IsNullOrWhiteSpace(_requiredDlcId)
                ? new[] { _requiredDlcId!.Trim() }
                : Array.Empty<string>();
        }

        public static ContentPackDefinition BaseGame(string contentPackId, string displayName) =>
            new(contentPackId, true, null, displayName);

        public static ContentPackDefinition AnyOf(string contentPackId, string displayName, params string[] entitlementIds) =>
            new(contentPackId, false, null, displayName, ContentAccessRuleMode.AnyOf, entitlementIds);

        public static ContentPackDefinition AllOf(string contentPackId, string displayName, params string[] entitlementIds) =>
            new(contentPackId, false, null, displayName, ContentAccessRuleMode.AllOf, entitlementIds);

        private static string[] NormalizeIds(IEnumerable<string>? ids)
        {
            if (ids == null) return Array.Empty<string>();
            var list = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in ids)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var trimmed = raw.Trim();
                if (seen.Add(trimmed)) list.Add(trimmed);
            }
            return list.ToArray();
        }
    }
}
