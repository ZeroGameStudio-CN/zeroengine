using System.Collections.Generic;

namespace POB.Extraction
{
    public static class ExtractionTrainingPassiveService
    {
        public static bool TryGetAvailablePassives(
            ExtractionProfileSaveData profile,
            List<ExtractionTrainingPassiveDefinition> definitions,
            IExtractionMetaProgressProvider metaProgress,
            List<ExtractionTrainingPassiveDefinition> results)
        {
            if (results == null) return false;
            results.Clear();
            if (!ExtractionFeatureSwitch.Enabled) return false;
            if (profile == null || definitions == null) return false;
            profile.EnsureInitialized();

            int trainingLevel = profile.Facilities.GetLevel(ExtractionFacilityType.Training);
            foreach (var definition in definitions)
            {
                if (definition == null || !definition.IsValid) continue;
                if (trainingLevel < definition.RequiredTrainingLevel) continue;
                if (!ExtractionMetaRequirements.AreMet(metaProgress, definition.RequiredSharedUnlockId,
                        in definition.RequiredSharedUnlockLevel, in definition.RequiredSharedTalentId)) continue;

                results.Add(definition);
            }

            return results.Count > 0;
        }
    }
}
