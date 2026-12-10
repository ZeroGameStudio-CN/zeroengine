using System;
using NUnit.Framework;
using ZeroEngine.Core.Content;
using ZeroEngine.Core.Diagnostics;

namespace ZeroEngine.Tests
{
    [TestFixture]
    public sealed class ContentGovernanceAndTelemetryTests
    {
        [TearDown]
        public void TearDown()
        {
            LoadingTelemetryRecorder.Clear();
        }

        [TestCase("hero.starter_01", true)]
        [TestCase("a", true)]
        [TestCase("item-sword.v2", true)]
        [TestCase("", false)]
        [TestCase("Hero.Starter", false)]
        [TestCase(".leading", false)]
        [TestCase("trailing_", false)]
        [TestCase("has space", false)]
        public void StableContentIdPolicy_ValidatesFormat(string value, bool expected)
        {
            Assert.That(StableContentIdPolicy.IsValid(value), Is.EqualTo(expected));
            Assert.That(
                StableContentIdPolicy.IsValidOptional(value),
                Is.EqualTo(string.IsNullOrEmpty(value) || expected));
        }

        [Test]
        public void ContentTierPolicy_EnforcesBuildSurfaceAndReferenceMatrix()
        {
            Assert.That(ContentTierPolicy.Parse("Production"), Is.EqualTo(ContentTier.Production));
            Assert.That(ContentTierPolicy.TryParse("Invalid", out var invalidTier), Is.False);
            Assert.That(invalidTier, Is.EqualTo(ContentTier.Unknown));

            Assert.That(ContentTierPolicy.IsIncluded(ContentBuildSurface.Release, ContentTier.Production), Is.True);
            Assert.That(ContentTierPolicy.IsIncluded(ContentBuildSurface.Release, ContentTier.Prototype), Is.False);
            Assert.That(ContentTierPolicy.IsIncluded(ContentBuildSurface.Development, ContentTier.Prototype), Is.True);
            Assert.That(ContentTierPolicy.IsIncluded(ContentBuildSurface.Development, ContentTier.Test), Is.False);
            Assert.That(ContentTierPolicy.IsIncluded(ContentBuildSurface.Automation, ContentTier.Test), Is.True);

            Assert.That(ContentTierPolicy.CanReference(ContentTier.Prototype, ContentTier.Production), Is.True);
            Assert.That(ContentTierPolicy.CanReference(ContentTier.Production, ContentTier.Prototype), Is.False);

            Assert.Throws<InvalidOperationException>(() =>
                ContentTierPolicy.EnsureIncluded(ContentBuildSurface.Release, ContentTier.Prototype, "item.proto"));
            Assert.Throws<InvalidOperationException>(() =>
                ContentTierPolicy.EnsureReferenceAllowed("quest.main", ContentTier.Production, "item.test", ContentTier.Test));
        }

        [Test]
        public void ContentIdAliasResolver_HandlesCanonicalRedirectTombstoneAndRejectsChainsOrCaseDrift()
        {
            var catalog = new ContentIdAliasCatalog(new[]
            {
                ContentIdAliasDefinition.Redirect("item", "weapon", "Legacy_Sword", "item.iron_sword"),
                ContentIdAliasDefinition.Tombstone("item", "weapon", "Removed_Dagger")
            });
            var resolver = new ContentIdAliasResolver(catalog);

            var canonical = resolver.Resolve("item", "weapon", "item.iron_sword");
            Assert.That(canonical.Status, Is.EqualTo(ContentIdResolutionStatus.Canonical));
            Assert.That(canonical.TryGetCanonicalId(out var canonicalId), Is.True);
            Assert.That(canonicalId, Is.EqualTo("item.iron_sword"));

            var redirected = resolver.Resolve("item", "weapon", "Legacy_Sword");
            Assert.That(redirected.Status, Is.EqualTo(ContentIdResolutionStatus.Redirected));
            Assert.That(redirected.CanonicalId, Is.EqualTo("item.iron_sword"));

            var removed = resolver.Resolve("item", "weapon", "Removed_Dagger");
            Assert.That(removed.Status, Is.EqualTo(ContentIdResolutionStatus.Removed));
            Assert.That(removed.IsRemoved, Is.True);
            Assert.That(removed.TryGetCanonicalId(out _), Is.False);

            Assert.Throws<ArgumentException>(() => resolver.Resolve("item", "weapon", "legacy_sword"));
            Assert.Throws<ArgumentException>(() => new ContentIdAliasCatalog(new[]
            {
                ContentIdAliasDefinition.Redirect("item", "weapon", "old_a", "item.mid"),
                ContentIdAliasDefinition.Redirect("item", "weapon", "item.mid", "item.final")
            }));
        }

        [Test]
        public void LoadingTelemetryRecorder_RecordsOwnerResourceKeyAndClears()
        {
            LoadingTelemetryRecorder.Clear();
            var start = LoadingTelemetryRecorder.BeginPhase();
            LoadingTelemetryRecorder.RecordPhase("UI.Open", start, true, "UI", "ui/title");
            LoadingTelemetryRecorder.RecordPhase(string.Empty, TimeSpan.FromMilliseconds(5), true);

            var samples = LoadingTelemetryRecorder.GetSamples();
            Assert.That(samples.Count, Is.EqualTo(1));
            Assert.That(samples[0].PhaseName, Is.EqualTo("UI.Open"));
            Assert.That(samples[0].Succeeded, Is.True);
            Assert.That(samples[0].Owner, Is.EqualTo("UI"));
            Assert.That(samples[0].ResourceKey, Is.EqualTo("ui/title"));
            Assert.That(samples[0].Duration, Is.GreaterThanOrEqualTo(TimeSpan.Zero));

            LoadingTelemetryRecorder.Clear();
            Assert.That(LoadingTelemetryRecorder.GetSamples().Count, Is.EqualTo(0));
        }
    }
}
