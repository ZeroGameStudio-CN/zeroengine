using System.Collections.Generic;
using NUnit.Framework;
using ZeroEngine.Inventory;

namespace POB.Extraction.Core.Package.Tests.Editor
{
    public class ExtractionProfileStoreContractTests
    {
        [TestCase(0)]
        [TestCase(3)]
        public void InventoryStateUsesRegistryIdentityAndRollsBackWithTheProfile(int count)
        {
            const string definition = "test-item";
            var profile = ExtractionProfileSerialization.FromJson("{\"SchemaVersion\":6}");
            var first = new ExtractionItemInstance("first", definition, 1);
            var second = new ExtractionItemInstance("second", definition, 1);
            Assert.That(first.CaptureInventoryState(), Is.Null);
            var checkpoint = new InventoryInstanceData("first", "test.charges", 1, count.ToString());
            Assert.That(first.TrySetInventoryState(checkpoint), Is.True);
            Assert.That(second.TrySetInventoryState(checkpoint), Is.False);
            Assert.That(profile.Items.Register(first) && profile.Items.Register(second), Is.True);
            Assert.That(profile.Items.Register(first), Is.False);
            Assert.That(first.TrySetInventoryState(new InventoryInstanceData("first", "test.charges", 1, "7")), Is.True);
            string disk = ExtractionProfileSerialization.ToJson(profile);
            var restored = ExtractionProfileSerialization.FromJson(disk);
            Assert.That(restored.Items.TryGet("first", out var item), Is.True);
            var record = item.CaptureInventoryState();
            Assert.That(record.InstanceId, Is.EqualTo("first"));
            Assert.That(record.PayloadType, Is.EqualTo("test.charges"));
            Assert.That(record.PayloadVersion, Is.EqualTo(1));
            Assert.That(record.PayloadJson, Is.EqualTo(checkpoint.PayloadJson));
            Assert.That(restored.Items.TryGet("second", out var fresh), Is.True);
            Assert.That(fresh.CaptureInventoryState(), Is.Null);
            Assert.That(new ExtractionItemInstance("first", definition, 2).TrySetInventoryState(record), Is.False);
            item.Quantity = 2;
            Assert.Throws<System.IO.InvalidDataException>(() => ExtractionProfileSerialization.ToJson(restored));
        }

        [Test]
        public void StatefulPickupAndCostRefundKeepTheSameItemAndChargeCount()
        {
            var definition = new ExtractionItemDefinition("kit", 1, 1, false, 1);
            var catalog = new ExtractionStaticItemCatalog();
            catalog.ItemDefinitions.Add(definition);
            var request = new ExtractionPickupAdapterRequest("original", "kit", 1, false, "test", "ground")
            { InventoryState = new InventoryInstanceData("original", "test.uses", 1, "3") };
            var adapter = new ExtractionCatalogPickupAdapter();
            Assert.That(adapter.TryCreatePickup(request, catalog, out var pickup), Is.True);
            var profile = ExtractionProfileSaveData.CreateEmpty();
            Assert.That(profile.Items.Register(pickup.Item), Is.True);
            Assert.That(profile.Stash.TryPlace(pickup.Item, definition, 0, 0, false), Is.True);
            Assert.That(profile.Ownership.Register("original", ExtractionInventoryContainerType.Stash), Is.True);
            var costs = new List<ExtractionItemCost> { new("kit", 1) };
            var containers = new List<ExtractionInventoryContainerType> { ExtractionInventoryContainerType.Stash };
            bool enabled = ExtractionFeatureSwitch.Enabled;
            try
            {
                ExtractionFeatureSwitch.SetEnabledForTests(true);
                Assert.That(ExtractionItemCostService.TryConsumeCosts(profile, costs, containers, out var receipt), Is.True);
                Assert.That(profile.Items.TryGet("original", out _), Is.False);
                Assert.That(ExtractionItemCostService.RestoreCosts(profile, receipt, catalog), Is.True);
            }
            finally { ExtractionFeatureSwitch.SetEnabledForTests(enabled); }
            Assert.That(profile.Items.TryGet("original", out var recovered), Is.True);
            Assert.That(recovered.CaptureInventoryState().PayloadJson, Is.EqualTo("3"));
            request.InstanceId = "other";
            Assert.That(adapter.TryCreatePickup(request, catalog, out _), Is.False);
        }

        [Test]
        public void Load_DraftMutationWithoutCommit_DoesNotChangeAuthority()
        {
            var store = CreateStore("old");
            var loaded = store.Load();

            Assert.IsTrue(loaded.TryCreateDraft(out var draft));
            draft.Profile.activeRaidId = "draft";

            Assert.AreEqual("old", store.Load().Profile.activeRaidId);
            Assert.AreEqual(loaded.Revision, store.Load().Revision);
        }

        [Test]
        public void Profile_LegacyMutableView_CanSeedInMemoryFixture()
        {
            var store = CreateStore("old");

            store.Profile.activeRaidId = "seeded";

            Assert.AreEqual("seeded", store.Load().Profile.activeRaidId);
        }

        [Test]
        public void Commit_ValidDraft_ReplacesAuthorityAndAdvancesRevision()
        {
            var store = CreateStore("old");
            var loaded = store.Load();
            Assert.IsTrue(loaded.TryCreateDraft(out var draft));
            draft.Profile.activeRaidId = "committed";

            ExtractionProfileCommitResult result = store.Commit(draft);

            Assert.IsTrue(result.Success);
            Assert.AreNotEqual(loaded.Revision, result.Revision);
            Assert.AreEqual("committed", store.Load().Profile.activeRaidId);
        }

        [TestCase(ExtractionProfileInMemoryCommitFault.Prepare, ExtractionProfileCommitFailure.PrepareFailed)]
        [TestCase(ExtractionProfileInMemoryCommitFault.Commit, ExtractionProfileCommitFailure.WriteFailed)]
        [TestCase(ExtractionProfileInMemoryCommitFault.Readback, ExtractionProfileCommitFailure.ReadbackFailed)]
        public void Commit_InjectedFault_PreservesAuthorityAndRevision(
            ExtractionProfileInMemoryCommitFault fault,
            ExtractionProfileCommitFailure expectedFailure)
        {
            var store = CreateStore("old");
            var loaded = store.Load();
            Assert.IsTrue(loaded.TryCreateDraft(out var draft));
            draft.Profile.activeRaidId = "new";
            store.NextCommitFault = fault;

            ExtractionProfileCommitResult result = store.Commit(draft);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(expectedFailure, result.Failure);
            Assert.AreEqual("old", store.Load().Profile.activeRaidId);
            Assert.AreEqual(loaded.Revision, store.Load().Revision);
        }

        [Test]
        public void Commit_StaleDraft_ReturnsConflictAndKeepsFirstCommit()
        {
            var store = CreateStore("old");
            var baseline = store.Load();
            Assert.IsTrue(baseline.TryCreateDraft(out var first));
            Assert.IsTrue(baseline.TryCreateDraft(out var stale));
            first.Profile.activeRaidId = "first";
            stale.Profile.activeRaidId = "stale";
            Assert.IsTrue(store.Commit(first).Success);

            ExtractionProfileCommitResult result = store.Commit(stale);

            Assert.IsFalse(result.Success);
            Assert.AreEqual(ExtractionProfileCommitFailure.RevisionConflict, result.Failure);
            Assert.AreEqual("first", store.Load().Profile.activeRaidId);
        }

        [Test]
        public void SaveProfile_ReturnsObservableCommitResult()
        {
            var store = CreateStore("old");
            ExtractionProfileSaveData profile = store.LoadProfile();
            profile.activeRaidId = "saved";

            ExtractionProfileCommitResult result = store.SaveProfile(profile);

            Assert.IsTrue(result.Success);
            Assert.AreEqual("saved", store.LoadProfile().activeRaidId);
        }

        [Test]
        public void Load_NewerSchema_IsReadOnlyAndCannotCreateDraft()
        {
            var store = new ExtractionInMemoryProfileStore(new ExtractionProfileSaveData
            {
                SchemaVersion = ExtractionProfileSaveData.CurrentSchemaVersion + 1,
                activeRaidId = "future"
            });

            ExtractionProfileLoadResult loaded = store.Load();

            Assert.IsTrue(loaded.IsReadOnly);
            Assert.IsFalse(loaded.CanCommit);
            Assert.AreEqual(ExtractionProfileLoadFailure.UnsupportedSchema, loaded.Failure);
            Assert.IsFalse(loaded.TryCreateDraft(out _));
            Assert.AreEqual("future", loaded.Profile.activeRaidId);
        }

        [Test]
        public void InMemoryBlob_TryCommitWithStaleRevision_ReturnsConflict()
        {
            var blob = new ExtractionInMemoryProfileBlobStore();
            ExtractionProfileBlobLoadResult missing = blob.Load();
            Assert.IsTrue(blob.TryCommit(missing.Revision, "{\"v\":1}").Success);

            ExtractionProfileBlobCommitResult result = blob.TryCommit(missing.Revision, "{\"v\":2}");

            Assert.IsFalse(result.Success);
            Assert.AreEqual(ExtractionProfileCommitFailure.RevisionConflict, result.Failure);
            Assert.IsTrue(blob.TryLoad(out string json));
            Assert.AreEqual("{\"v\":1}", json);
        }

        private static ExtractionInMemoryProfileStore CreateStore(string activeRaidId)
        {
            return new ExtractionInMemoryProfileStore(new ExtractionProfileSaveData
            {
                activeRaidId = activeRaidId
            });
        }
    }
}
