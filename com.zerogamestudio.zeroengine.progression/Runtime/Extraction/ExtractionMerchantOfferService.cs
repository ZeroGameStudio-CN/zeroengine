using System.Collections.Generic;

namespace POB.Extraction
{
    public static class ExtractionMerchantOfferService
    {
        public static bool TryGetAvailableOffers(
            ExtractionProfileSaveData profile,
            List<ExtractionMerchantOfferDefinition> offers,
            IExtractionItemCatalog itemCatalog,
            IExtractionMetaProgressProvider metaProgress,
            List<ExtractionMerchantOfferDefinition> results)
        {
            if (results == null) return false;
            results.Clear();
            if (!ExtractionFeatureSwitch.Enabled) return false;
            if (profile == null || offers == null || itemCatalog == null) return false;
            profile.EnsureInitialized();

            int merchantLevel = profile.Facilities.GetLevel(ExtractionFacilityType.Merchant);
            foreach (var offer in offers)
            {
                if (offer == null || !offer.IsValid) continue;
                if (merchantLevel < offer.RequiredMerchantLevel) continue;
                if (!HasCatalogItems(offer, itemCatalog)) continue;
                if (!ExtractionMetaRequirements.AreMet(metaProgress, offer.RequiredSharedUnlockId,
                        in offer.RequiredSharedUnlockLevel, in offer.RequiredSharedTalentId)) continue;

                results.Add(offer);
            }

            return results.Count > 0;
        }

        private static bool HasCatalogItems(
            ExtractionMerchantOfferDefinition offer,
            IExtractionItemCatalog itemCatalog)
        {
            if (!itemCatalog.TryGetItemDefinition(offer.ItemDefinitionId, out _)) return false;
            return offer.UsesSharedBloodSample
                   || itemCatalog.TryGetItemDefinition(offer.PriceItemDefinitionId, out _);
        }
    }
}
