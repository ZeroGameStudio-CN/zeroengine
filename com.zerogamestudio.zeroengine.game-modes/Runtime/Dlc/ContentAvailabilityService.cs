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

            var now = _utcNowUnixSeconds();
            return def.AccessRuleMode == ContentAccessRuleMode.AllOf
                ? EvaluateAllOf(def, ids, now)
                : EvaluateAnyOf(def, ids, now);
        }

        public bool ShouldShowPurchasePrompt(string? contentPackId)
        {
            var res = CanUseContent(contentPackId);
            return !res.Available && res.Status == ContentAvailabilityStatus.DlcNotOwned;
        }

        private ContentAvailabilityResult EvaluateAnyOf(ContentPackDefinition def, IReadOnlyList<string> ids, long now)
        {
            string? ownedNotInstalledId = null;
            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                var ent = _entitlementService?.GetEntitlement(id) ?? DlcEntitlement.Unavailable;
                if (ent.CanUseAt(now))
                    return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.Available, id, ent.Source);
                if (ownedNotInstalledId == null && ent.IsOwnedAt(now) && !ent.Installed)
                    ownedNotInstalledId = id;
            }

            if (ownedNotInstalledId != null)
                return new ContentAvailabilityResult(def.ContentPackId, ownedNotInstalledId, ContentAvailabilityStatus.DlcNotInstalled);
            return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.DlcNotOwned);
        }

        private ContentAvailabilityResult EvaluateAllOf(ContentPackDefinition def, IReadOnlyList<string> ids, long now)
        {
            string? firstNotInstalled = null;
            string? firstGrantedId = null;
            string? firstGrantedSource = null;
            for (var i = 0; i < ids.Count; i++)
            {
                var id = ids[i];
                var ent = _entitlementService?.GetEntitlement(id) ?? DlcEntitlement.Unavailable;
                if (!ent.IsOwnedAt(now))
                    return new ContentAvailabilityResult(def.ContentPackId, id, ContentAvailabilityStatus.DlcNotOwned);
                if (!ent.Installed)
                {
                    firstNotInstalled ??= id;
                    continue;
                }
                if (firstGrantedId == null)
                {
                    firstGrantedId = id;
                    firstGrantedSource = ent.Source;
                }
            }

            if (firstNotInstalled != null)
                return new ContentAvailabilityResult(def.ContentPackId, firstNotInstalled, ContentAvailabilityStatus.DlcNotInstalled);
            return new ContentAvailabilityResult(def.ContentPackId, def.RequiredDlcId, ContentAvailabilityStatus.Available, firstGrantedId, firstGrantedSource);
        }
    }
}
