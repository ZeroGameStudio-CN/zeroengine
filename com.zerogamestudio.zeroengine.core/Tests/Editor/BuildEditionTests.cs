using System;
using System.IO;
using NUnit.Framework;
using ZeroEngine.Build;
using ZeroEngine.Core.Content;

namespace ZeroEngine.Tests.Editor
{
    [TestFixture]
    public sealed class BuildEditionTests
    {
        [TearDown]
        public void TearDown()
        {
            BuildDistribution.ConfigureResourcePath(BuildDistribution.DefaultResourcePath);
            BuildDistribution.ResetCache();
        }

        [Test]
        public void LegacyJsonWithoutEditionFields_InfersFullOrOfflineDemoCompatibly()
        {
            BuildDistributionSnapshot local = BuildDistribution.ParseFromJson("{\"distributionChannel\":\"local\"}");
            Assert.That(local.Edition.EditionId, Is.EqualTo(BuildEditionIds.Full));
            Assert.That(local.Edition.BuildSurface, Is.EqualTo(ContentBuildSurface.Release));
            Assert.That(local.Edition.IsFullEdition, Is.True);
            Assert.That(local.Edition.IsDemoEdition, Is.False);
            Assert.That(local.Edition.HasStorageIsolation, Is.False);
            Assert.That(local.Edition.IsContentTierAllowed(ContentTier.Production), Is.True);
            Assert.That(local.Edition.IsContentTierAllowed(ContentTier.Prototype), Is.False);
            Assert.That(local.Edition.IsContentPackAllowed("any.pack"), Is.True);

            BuildDistributionSnapshot offlineDemo = BuildDistribution.ParseFromJson("{\"distributionChannel\":\"OfflineDemo\"}");
            Assert.That(offlineDemo.Edition.EditionId, Is.EqualTo(BuildEditionIds.OfflineDemo));
            Assert.That(offlineDemo.Edition.BuildSurface, Is.EqualTo(ContentBuildSurface.PublicDemo));
            Assert.That(offlineDemo.Edition.IsDemoEdition, Is.True);
            Assert.That(offlineDemo.Edition.IsFullEdition, Is.False);
        }

        [Test]
        public void FullEditionMetadataJson_ParsesSurfacePacksStorageAndProfileOverride()
        {
            const string json =
                "{" +
                "\"distributionChannel\":\"steam\"," +
                "\"flags\":[\"public_demo_cta\"]," +
                "\"editionId\":\"PublicDemo\"," +
                "\"buildSurface\":\"PublicDemo\"," +
                "\"profileId\":\"experience.steam_demo\"," +
                "\"experienceProfileAddress\":\"Config/DemoExperienceProfile\"," +
                "\"storageNamespace\":\"steam-demo-v1\"," +
                "\"allowedContentPacks\":[\"base.game\",\"chapter.01\",\"BASE.GAME\"]," +
                "\"storefrontTarget\":\"steam.wishlist\"" +
                "}";

            BuildDistributionSnapshot snap = BuildDistribution.ParseFromJson(json);
            BuildEditionProfile edition = snap.Edition;
            Assert.That(snap.IsSteam, Is.True);
            Assert.That(edition.IsValid, Is.True);
            Assert.That(edition.EditionId, Is.EqualTo(BuildEditionIds.PublicDemo));
            Assert.That(edition.BuildSurface, Is.EqualTo(ContentBuildSurface.PublicDemo));
            Assert.That(edition.IsDemoEdition, Is.True);
            Assert.That(edition.IsFullEdition, Is.False);
            Assert.That(edition.ProfileId, Is.EqualTo("experience.steam_demo"));
            Assert.That(edition.ResolveExperienceProfileAddress("Config/Default"), Is.EqualTo("Config/DemoExperienceProfile"));
            Assert.That(edition.StorageNamespace, Is.EqualTo("steam-demo-v1"));
            Assert.That(edition.HasStorageIsolation, Is.True);
            Assert.That(edition.RestrictContentPacks, Is.True);
            Assert.That(edition.IsContentPackAllowed("base.game"), Is.True);
            Assert.That(edition.IsContentPackAllowed("CHAPTER.01"), Is.True);
            Assert.That(edition.IsContentPackAllowed("chapter.02"), Is.False);
            Assert.That(edition.IsContentPackAllowed(""), Is.False);
            Assert.That(edition.StorefrontTarget, Is.EqualTo("steam.wishlist"));
            Assert.That(edition.IsContentTierAllowed(ContentTier.Production), Is.True);
            Assert.That(edition.IsContentTierAllowed(ContentTier.Prototype), Is.False);
        }

        [Test]
        public void MalformedStorageNamespaceOrProfileAddress_FailsClosedWithoutProductionFallback()
        {
            const string badStorageJson =
                "{\"distributionChannel\":\"steam\",\"editionId\":\"public_demo\",\"storageNamespace\":\"../escape\"}";
            BuildDistributionSnapshot badStorage = BuildDistribution.ParseFromJson(badStorageJson);
            Assert.That(badStorage.Edition.HasInvalidStorageNamespace, Is.True);
            Assert.That(badStorage.Edition.HasStorageIsolation, Is.True);
            Assert.That(badStorage.Edition.IsValid, Is.False);

            string tempRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineEditionTests_" + Guid.NewGuid().ToString("N"));
            Assert.Throws<InvalidOperationException>(() =>
                BuildStorageIsolation.TryResolveIsolatedDirectory(tempRoot, badStorage.Edition, out _));
            Assert.Throws<InvalidOperationException>(() =>
                BuildStorageIsolation.QualifyPreferenceKey("Audio.Volume", badStorage.Edition));

            const string badAddressJson =
                "{\"distributionChannel\":\"steam\",\"editionId\":\"public_demo\",\"experienceProfileAddress\":\"Config/../Secret\"}";
            BuildDistributionSnapshot badAddress = BuildDistribution.ParseFromJson(badAddressJson);
            Assert.That(badAddress.Edition.HasInvalidExperienceProfileAddress, Is.True);
            Assert.Throws<InvalidOperationException>(() =>
                badAddress.Edition.ResolveExperienceProfileAddress("Config/Default"));
        }

        [Test]
        public void RestrictContentPacksTrueWithEmptyAllowlist_DeniesAllPacksFailClosed()
        {
            const string json =
                "{\"distributionChannel\":\"steam\",\"editionId\":\"public_demo\",\"restrictContentPacks\":true,\"allowedContentPacks\":[]}";
            BuildDistributionSnapshot snap = BuildDistribution.ParseFromJson(json);
            Assert.That(snap.Edition.RestrictContentPacks, Is.True);
            Assert.That(snap.Edition.IsContentPackAllowed("base.game"), Is.False);
        }

        [Test]
        public void BuildStorageIsolation_ResolvesCreatesProbesAndQualifiesKeys()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "ZeroEngineStorageIso_" + Guid.NewGuid().ToString("N"));
            try
            {
                var edition = new BuildEditionProfile(
                    editionId: BuildEditionIds.PublicDemo,
                    buildSurface: ContentBuildSurface.PublicDemo,
                    storageNamespace: "demo-slot-1");

                using (BuildDistribution.BeginEditionTestOverride(edition, BuildDistributionChannels.Steam))
                {
                    Assert.That(BuildDistribution.IsDemoEdition, Is.True);
                    Assert.That(BuildDistribution.EditionId, Is.EqualTo(BuildEditionIds.PublicDemo));
                    Assert.That(BuildStorageIsolation.TryGetCurrentStorageDirectory(tempRoot, out string dir, "InternalDemo"), Is.True);
                    Assert.That(dir, Is.EqualTo(Path.Combine(Path.GetFullPath(tempRoot), "InternalDemo", "demo-slot-1")));

                    BuildStorageIsolation.EnsureOwnedWritableDirectory(dir);
                    Assert.That(Directory.Exists(dir), Is.True);
                    Assert.That(Directory.GetFiles(dir).Length, Is.EqualTo(0));

                    Assert.That(
                        BuildStorageIsolation.GetCurrentPreferenceKey("Graphics.Preset", "P5.Edition"),
                        Is.EqualTo("P5.Edition.demo-slot-1.Graphics.Preset"));
                }

                // Back to default full edition: no storage isolation, preference key unchanged.
                Assert.That(BuildStorageIsolation.TryGetCurrentStorageDirectory(tempRoot, out string fullDir), Is.False);
                Assert.That(fullDir, Is.Null);
                Assert.That(BuildStorageIsolation.GetCurrentPreferenceKey("Graphics.Preset"), Is.EqualTo("Graphics.Preset"));
            }
            finally
            {
                if (Directory.Exists(tempRoot))
                    Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
