using System;
using System.Collections.Generic;

#nullable enable

namespace ZeroEngine.Dlc
{
    public sealed class ContentAvailabilityService
    {
        private readonly ContentPackCatalog? _catalog;
        private readonly IDlcEntitlementService? _entitlementService;
        private readonly Func<long> _utcNowUnixSeconds;

        public ContentAvailabilityService(ContentPackCatalog? catalog, IDlcEntitlementService? entitlementService)
            : this(catalog, entitlementService, null)
        {
        }

        public ContentAvailabilityService(
            ContentPackCatalog? catalog,
            IDlcEntitlementService? entitlementService,
            Func<long>? utcNowUnixSeconds)
        {
            _catalog = catalog;
            _entitlementService = entitlementService;
            _utcNowUnixSeconds = utcNowUnixSeconds ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        }

        public ContentAvailabilityResult CanUseContent(string? contentPackId)
        {
            if (_catalog == null || !_catalog.TryGetContentPack(contentPackId, out var def))
                return new ContentAvailabilityResult(contentPackId, null, ContentAvailabilityStatus.MissingContentPack);

            if (def.IncludedInBaseGame)
                return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.Available, null, "base_game");

            var ids = def.GetEffectiveEntitlementIds();
            if (ids.Count == 0)
                return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.InvalidContentPack);

            if (_entitlementService == null)
                return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.ProviderUnavailable);

            var now = _utcNowUnixSeconds();
            return def.AccessRuleMode == ContentAccessRuleMode.AllOf
                ? EvaluateAllOf(def, ids, now)
                : EvaluateAnyOf(def, ids, now);
        }

        public ContentAvailabilityResult CanUseAsset(string? assetId)
        {
            if (_catalog == null || !_catalog.TryGetOwnerPackForAsset(assetId, out var ownerPack))
                return new ContentAvailabilityResult(null, null, ContentAvailabilityStatus.Available, null, "unrestricted");

            return CanUseContent(ownerPack.ContentPackId);
        }

        public bool ShouldShowPurchasePrompt(string? contentPackId)
        {
            var res = CanUseContent(contentPackId);
            return !res.Available && res.Status == ContentAvailabilityStatus.DlcNotOwned;
        }

        private ContentAvailabilityResult EvaluateAnyOf(ContentPackDefinition def, IReadOnlyList<string> ids, long now)
        {
            string? ownedNotInstalledId = null;
            string? providerUnavailableId = null;
            string? unknownId = null;
            string? expiredId = null;

            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                var ent = _entitlementService!.GetEntitlement(id);
                var status = ent.GetStatusAt(now);
                switch (status)
                {
                    case DlcEntitlementStatus.Usable:
                        return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.Available, id, ent.Source);
                    case DlcEntitlementStatus.OwnedNotInstalled:
                        ownedNotInstalledId ??= id;
                        break;
                    case DlcEntitlementStatus.ProviderUnavailable:
                        providerUnavailableId ??= id;
                        break;
                    case DlcEntitlementStatus.Unknown:
                        unknownId ??= id;
                        break;
                    case DlcEntitlementStatus.Expired:
                        expiredId ??= id;
                        break;
                }
            }

            if (ownedNotInstalledId != null)
                return new ContentAvailabilityResult(def.ContentPackId, ownedNotInstalledId, ContentAvailabilityStatus.DlcNotInstalled);
            if (providerUnavailableId != null)
                return new ContentAvailabilityResult(def.ContentPackId, providerUnavailableId, ContentAvailabilityStatus.ProviderUnavailable);
            if (unknownId != null)
                return new ContentAvailabilityResult(def.ContentPackId, unknownId, ContentAvailabilityStatus.Unknown);
            if (expiredId != null)
                return new ContentAvailabilityResult(def.ContentPackId, expiredId, ContentAvailabilityStatus.EntitlementExpired);

            return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.DlcNotOwned);
        }

        private ContentAvailabilityResult EvaluateAllOf(ContentPackDefinition def, IReadOnlyList<string> ids, long now)
        {
            string? firstNotInstalled = null;
            string? firstProviderUnavailable = null;
            string? firstUnknown = null;
            string? firstExpired = null;
            string? firstGrantedId = null;
            string? firstGrantedSource = null;

            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                var ent = _entitlementService!.GetEntitlement(id);
                var status = ent.GetStatusAt(now);
                switch (status)
                {
                    case DlcEntitlementStatus.Usable:
                        if (firstGrantedId == null)
                        {
                            firstGrantedId = id;
                            firstGrantedSource = ent.Source;
                        }
                        break;
                    case DlcEntitlementStatus.OwnedNotInstalled:
                        firstNotInstalled ??= id;
                        break;
                    case DlcEntitlementStatus.ProviderUnavailable:
                        firstProviderUnavailable ??= id;
                        break;
                    case DlcEntitlementStatus.Unknown:
                        firstUnknown ??= id;
                        break;
                    case DlcEntitlementStatus.Expired:
                        firstExpired ??= id;
                        break;
                    default:
                        return new ContentAvailabilityResult(def.ContentPackId, id, ContentAvailabilityStatus.DlcNotOwned);
                }
            }

            if (firstProviderUnavailable != null)
                return new ContentAvailabilityResult(def.ContentPackId, firstProviderUnavailable, ContentAvailabilityStatus.ProviderUnavailable);
            if (firstUnknown != null)
                return new ContentAvailabilityResult(def.ContentPackId, firstUnknown, ContentAvailabilityStatus.Unknown);
            if (firstExpired != null)
                return new ContentAvailabilityResult(def.ContentPackId, firstExpired, ContentAvailabilityStatus.EntitlementExpired);
            if (firstNotInstalled != null)
                return new ContentAvailabilityResult(def.ContentPackId, firstNotInstalled, ContentAvailabilityStatus.DlcNotInstalled);

            return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.Available, firstGrantedId, firstGrantedSource);
        }
    }
}
