using System.Collections.Generic;
using NUnit.Framework;

namespace POB.Extraction.Core.Package.Tests.Editor
{
    public sealed class ExtractionMetaRequirementsTests : IExtractionItemCatalog, IExtractionMetaProgressProvider
    {
        private string calls;
        private bool wasEnabled;

        [SetUp]
        public void Enable()
        {
            wasEnabled = ExtractionFeatureSwitch.Enabled;
            ExtractionFeatureSwitch.SetEnabledForTests(true);
        }

        [TearDown]
        public void Restore() => ExtractionFeatureSwitch.SetEnabledForTests(wasEnabled);

        public bool TryGetItemDefinition(string id, out ExtractionItemDefinition item)
        {
            item = null;
            return id == "item";
        }

        public int GetSharedUnlockLevel(string id)
        {
            calls += "U";
            return id == "key" ? 2 : 0;
        }

        public bool HasSharedTalent(string id)
        {
            calls += "T";
            return id == "skill";
        }

        [TestCase(null, 0, null, false, true, "")]
        [TestCase("", -1, "", true, true, "")]
        [TestCase("key", 1, null, false, false, "")]
        [TestCase(null, 0, "skill", false, false, "")]
        [TestCase("key", -1, "skill", true, false, "")]
        [TestCase("key", 0, "skill", true, false, "")]
        [TestCase("key", 3, "skill", true, false, "U")]
        [TestCase("other", 1, null, true, false, "U")]
        [TestCase("key", 2, null, true, true, "U")]
        [TestCase(null, 0, "skill", true, true, "T")]
        [TestCase("key", 1, "other", true, false, "UT")]
        [TestCase("key", 2, "skill", true, true, "UT")]
        public void ServicesHonorUnlockBeforeTalent(string key, int level, string talent,
            bool supplied, bool expected, string expectedCalls)
        {
            var profile = ExtractionProfileSaveData.CreateEmpty();
            foreach (ExtractionFacilityType type in System.Enum.GetValues(typeof(ExtractionFacilityType)))
                profile.Facilities.TrySetLevel(type, 1);
            IExtractionMetaProgressProvider progress = supplied ? this : null;
            calls = "";
            void Check(string service, bool result)
            {
                Assert.That(result, Is.EqualTo(expected), service);
                Assert.That(calls, Is.EqualTo(expectedCalls), service);
                calls = "";
            }

            var hint = new ExtractionIntelHintDefinition("hint", "map", 1)
                { RequiredSharedUnlockId = key, RequiredSharedUnlockLevel = level, RequiredSharedTalentId = talent };
            Check("intel", ExtractionIntelHintService.TryGetAvailableHints(profile, new() { hint }, "map", progress, new()));
            var passive = new ExtractionTrainingPassiveDefinition("passive", 1, 1)
                { RequiredSharedUnlockId = key, RequiredSharedUnlockLevel = level, RequiredSharedTalentId = talent };
            Check("training", ExtractionTrainingPassiveService.TryGetAvailablePassives(profile, new() { passive }, progress, new()));
            var offer = new ExtractionMerchantOfferDefinition("offer", "item", 1, "item", 1, 1)
                { RequiredSharedUnlockId = key, RequiredSharedUnlockLevel = level, RequiredSharedTalentId = talent };
            Check("merchant", ExtractionMerchantOfferService.TryGetAvailableOffers(profile, new() { offer }, this, progress, new()));
            var recipe = new ExtractionCraftingRecipeDefinition("recipe", "item", 1, 1)
                { RequiredSharedUnlockId = key, RequiredSharedUnlockLevel = level, RequiredSharedTalentId = talent };
            recipe.Ingredients.Add(new ExtractionCraftingIngredient("item", 1));
            Check("craft", ExtractionCraftingRecipeService.TryGetAvailableRecipes(profile, new() { recipe }, this, progress, new()));
            var medical = new ExtractionMedicalTreatmentDefinition("aid", "hurt", "item", 1, 1)
                { RequiredSharedUnlockId = key, RequiredSharedUnlockLevel = level, RequiredSharedTalentId = talent };
            Check("medical", ExtractionMedicalTreatmentService.TryGetAvailableTreatments(profile, new() { medical }, this, "hurt", progress, new()));
            var facility = new ExtractionFacilityDefinition(ExtractionFacilityType.Intel, 2)
                { RequiredSharedUnlockId = key, RequiredSharedUnlockLevel = level, RequiredSharedTalentId = talent };
            facility.Effects.Add(new ExtractionFacilityEffect("effect", 1));
            Check("upgrade", ExtractionFacilityUpgradePlanService.TryGetNextUpgradePlan(profile, new() { facility },
                ExtractionFacilityType.Intel, progress, out _));
        }
    }
}
