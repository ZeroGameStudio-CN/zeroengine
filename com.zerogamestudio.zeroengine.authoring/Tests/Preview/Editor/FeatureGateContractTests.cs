using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEditor.Build;
using UnityEngine;
using ZeroEngine.Preview.Editor;

namespace ZeroEngine.Preview.Tests
{
    public sealed class FeatureGateContractTests
    {
        private readonly List<string> registeredIds = new();

        [TearDown]
        public void TearDown()
        {
            foreach (string id in registeredIds)
                FeatureGateRuntime.UnregisterForTests(id);
            registeredIds.Clear();
        }

        private string UniqueId(string prefix)
        {
            string id = $"{prefix}-{Guid.NewGuid():N}";
            registeredIds.Add(id);
            return id;
        }

        [FeatureGate(
            "test-attr-type-gate",
            "Attribute Type Gate",
            FeatureReleaseStage.InDevelopment,
            Group = "开发中",
            DevelopmentAssetRoots = new[] { "Assets/Content/Development/test-attr-type-gate" },
            ProductionBinding = "SampleHost.Attach")]
        private sealed class SyntheticAttributedHost
        {
            [FeatureGate(
                "test-attr-field-gate",
                "Attribute Field Gate",
                FeatureReleaseStage.DisabledByDefault,
                Group = "待发布",
                DevelopmentAssetRoots = new[] { "Assets/Content/Development/test-attr-field-gate" })]
            public static readonly string GateMarker = "test-attr-field-gate";
        }

        private sealed class SyntheticProvider : IFeatureGateProvider
        {
            private readonly FeatureGateDescriptor[] items;
            public SyntheticProvider(params FeatureGateDescriptor[] items) => this.items = items;
            public IEnumerable<FeatureGateDescriptor> GetFeatureGates() => items;
        }

        [Test]
        public void UnregisteredGateIsFailClosedAndDoesNotPolluteFutureReleasedRegistration()
        {
            string id = UniqueId("failclosed");
            Assert.That(FeatureGateRuntime.IsEnabled(id), Is.False);
            Assert.That(FeatureGateRuntime.TryGet(id, out _), Is.False);

            var released = new FeatureGateDescriptor(id, "Released After Read", FeatureReleaseStage.Released);
            var handle = FeatureGateRuntime.Gate(released);
            Assert.That(handle.IsEnabled, Is.True);
            Assert.That(FeatureGateRuntime.IsEnabled(id), Is.True);
        }

        [Test]
        public void NonReleasedStagesDefaultOffAndToggleSafelyThroughPreviewController()
        {
            string devId = UniqueId("dev-stage");
            string darkId = UniqueId("dark-stage");
            var devGate = new FeatureGateDescriptor(
                devId,
                "Dev Feature",
                FeatureReleaseStage.InDevelopment,
                developmentAssetRoots: new[] { "Assets/Content/Development/dev-feature" },
                productionBinding: "MainBootstrap.EnableDevFeature",
                permanentPaths: new[] { "Assets/Scripts/DevFeature" },
                adoptionChecks: new[] { "EditMode tests pass", "Release build verified" });
            var darkGate = new FeatureGateDescriptor(darkId, "Dark Launch", FeatureReleaseStage.DisabledByDefault);

            Assert.That(devGate.ProductionEnabled, Is.False);
            Assert.That(devGate.RequiresAssetIsolation, Is.True);
            Assert.That(darkGate.ProductionEnabled, Is.False);
            Assert.That(darkGate.RequiresAssetIsolation, Is.True);

            var observedChanges = new List<bool>();
            var devReg = FeatureGateRuntime.CreateToggleRegistration(devGate, onChanged: v => observedChanges.Add(v));
            var darkReg = FeatureGateRuntime.CreateToggleRegistration(darkGate);

            Assert.That(FeatureGateRuntime.IsEnabled(devId), Is.False);
            Assert.That(FeatureGateRuntime.IsEnabled(darkId), Is.False);

            using (var prodController = new PreviewController(new[] { devReg }, () => new PreviewContext(false, true)))
            {
                string denied = prodController.ExecuteAsync("on", devId).GetAwaiter().GetResult();
                Assert.That(denied, Does.Contain("正式运行环境"));
                Assert.That(FeatureGateRuntime.IsEnabled(devId), Is.False);
            }

            using (var devController = new PreviewController(new[] { devReg, darkReg }, () => new PreviewContext(true, true)))
            {
                string onStatus = devController.ExecuteAsync("on", devId).GetAwaiter().GetResult();
                Assert.That(onStatus, Does.Contain("开启"));
                Assert.That(FeatureGateRuntime.IsEnabled(devId), Is.True);
                Assert.That(FeatureGateRuntime.IsEnabled(darkId), Is.False);

                devController.Reset(PreviewResetReason.PlayModeExit);
                Assert.That(FeatureGateRuntime.IsEnabled(devId), Is.False);
            }

            Assert.That(observedChanges, Is.EqualTo(new[] { true, false }));

            string adoption = PreviewAdoptionPlan.Describe(new[] { devReg });
            Assert.That(adoption, Does.Contain("发布阶段：开发中（默认关闭）"));
            Assert.That(adoption, Does.Contain("Assets/Content/Development/dev-feature"));
            Assert.That(adoption, Does.Contain("MainBootstrap.EnableDevFeature"));
        }

        [Test]
        public void ConflictingDeclarationForSameIdIsRejected()
        {
            string id = UniqueId("conflict");
            var first = new FeatureGateDescriptor(id, "One", FeatureReleaseStage.InDevelopment);
            var identical = new FeatureGateDescriptor(id, "One", FeatureReleaseStage.InDevelopment);
            var conflicting = new FeatureGateDescriptor(id, "One", FeatureReleaseStage.Released);

            var handle1 = FeatureGateRuntime.Register(first);
            var handle2 = FeatureGateRuntime.Register(identical);
            Assert.That(handle2, Is.SameAs(handle1));
            Assert.Throws<InvalidOperationException>(() => FeatureGateRuntime.Register(conflicting));
        }

        [Test]
        public void DeclarativeDiscoveryCombinesAttributesProvidersAndAssetsWithoutSharedRegistryEdits()
        {
            string providerId = UniqueId("provider");
            string assetId = UniqueId("asset");
            registeredIds.Add("test-attr-type-gate");
            registeredIds.Add("test-attr-field-gate");

            var providerGate = new FeatureGateDescriptor(
                providerId,
                "Provider Gate",
                FeatureReleaseStage.InDevelopment,
                developmentAssetRoots: new[] { "Assets/Content/Development/provider-gate" });

            var asset = ScriptableObject.CreateInstance<FeatureGateAsset>();
            try
            {
                asset.ConfigureForTests(
                    assetId,
                    "Asset Gate",
                    FeatureReleaseStage.DisabledByDefault,
                    gateDevelopmentAssetRoots: new[] { "Assets/Content/Development/asset-gate" });

                FieldInfo markerField = typeof(SyntheticAttributedHost).GetField(nameof(SyntheticAttributedHost.GateMarker));
                var discovered = FeatureGateDiscovery.DiscoverFromSources(
                    attributedTypes: new[] { typeof(SyntheticAttributedHost) },
                    attributedFields: new[] { markerField },
                    providers: new[] { new SyntheticProvider(providerGate) },
                    assets: new[] { asset });

                var ids = discovered.Select(d => d.Id).ToArray();
                Assert.That(ids, Does.Contain("test-attr-type-gate"));
                Assert.That(ids, Does.Contain("test-attr-field-gate"));
                Assert.That(ids, Does.Contain(providerId));
                Assert.That(ids, Does.Contain(assetId));
                Assert.That(discovered.All(d => !d.ProductionEnabled), Is.True);

                var registrations = FeatureGateDiscovery.BuildRegistrations(discovered);
                Assert.That(registrations.Count, Is.EqualTo(4));
                Assert.That(asset.IsEnabled, Is.False);

                // Duplicate custom ID is rejected unless override is explicit
                var customOverride = new PreviewRegistration(
                    providerGate.ToPreviewDefinition(PreviewMode.Toggle),
                    new DelegatePreviewAdapter(status: () => "custom", execute: (_, _) => Task.FromResult("custom")));
                Assert.Throws<ArgumentException>(() =>
                    FeatureGateDiscovery.BuildRegistrations(discovered, new[] { customOverride }, allowCustomOverride: false));

                var merged = FeatureGateDiscovery.BuildRegistrations(discovered, new[] { customOverride }, allowCustomOverride: true);
                Assert.That(merged.Single(r => r.Definition.Id == providerId).Adapter.ReadStatus(), Is.EqualTo("custom"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
            }
        }

        [Test]
        public void IsolationAuditDetectsLeakedUnreleasedAssetsAndAllowsReleasedAssets()
        {
            var devGate = new FeatureGateDescriptor(
                "boss-intro",
                "Boss Intro",
                FeatureReleaseStage.InDevelopment,
                developmentAssetRoots: new[] { "Assets/Content/Development/boss-intro" });
            var releasedGate = new FeatureGateDescriptor(
                "shipped-ui",
                "Shipped UI",
                FeatureReleaseStage.Released,
                developmentAssetRoots: new[] { "Assets/Content/Development/shipped-ui" });

            var cleanReport = FeatureGateIsolationAudit.Evaluate(
                new[] { devGate, releasedGate },
                new[]
                {
                    "Assets/Scenes/MainMenu.unity",
                    "Assets/Content/Development/shipped-ui/Panel.prefab",
                    "Assets/Content/Development/boss-intro-extra/Other.prefab"
                });
            Assert.That(cleanReport.IsClean, Is.True);
            Assert.DoesNotThrow(() => FeatureGateBuildGuard.AssertClean(cleanReport));

            var leakedReport = FeatureGateIsolationAudit.Evaluate(
                new[] { devGate, releasedGate },
                new[]
                {
                    "Assets/Scenes/MainMenu.unity",
                    "Assets/Content/Development/boss-intro/BossIntroTest.unity",
                    "Assets/Content/Development/boss-intro/Resources/Config.asset"
                });
            Assert.That(leakedReport.IsClean, Is.False);
            Assert.That(leakedReport.Violations.Count, Is.EqualTo(2));
            Assert.That(leakedReport.FormatSummary(), Does.Contain("boss-intro"));
            Assert.Throws<BuildFailedException>(() => FeatureGateBuildGuard.AssertClean(leakedReport));
        }

        [Test]
        public void BroadOrInvalidDevelopmentAssetRootsAreRejectedAtDeclaration()
        {
            foreach (string invalidRoot in new[]
            {
                "Assets",
                "Packages",
                "../Outside/Feature",
                "Assets/../Escape",
                "C:/Abs/Path",
                "Assets/Wild/*/Root",
                "OtherRoot/Feature"
            })
            {
                Assert.Throws<ArgumentException>(() =>
                    new FeatureGateDescriptor("valid-id", "Title", FeatureReleaseStage.InDevelopment, developmentAssetRoots: new[] { invalidRoot }),
                    "Expected invalid root to fail: " + invalidRoot);
            }
        }

        [Test]
        public void InventorySummarizesClosedGatesFiltersByStageAndFormatsLabelsReadOnly()
        {
            string devId = UniqueId("inv-dev");
            string darkId = UniqueId("inv-dark");
            string relId = UniqueId("inv-rel");

            var devGate = new FeatureGateDescriptor(
                devId,
                "Dev Gate",
                FeatureReleaseStage.InDevelopment,
                developmentAssetRoots: new[] { "Assets/Content/Development/inv-dev" });
            var darkGate = new FeatureGateDescriptor(darkId, "Dark Gate", FeatureReleaseStage.DisabledByDefault);
            var relGate = new FeatureGateDescriptor(relId, "Released Gate", FeatureReleaseStage.Released);

            var legacyEntry = new PreviewRegistration(
                new PreviewDefinition("legacy-preview", "Legacy Preview", "其他预览", "rule", "cmd", PreviewMode.Toggle),
                new DelegatePreviewAdapter(status: () => "legacy-status", execute: (_, _) => Task.FromResult("legacy")));

            var registrations = new[]
            {
                FeatureGateRuntime.CreateToggleRegistration(devGate),
                FeatureGateRuntime.CreateToggleRegistration(darkGate),
                FeatureGateRuntime.CreateToggleRegistration(relGate),
                legacyEntry
            };

            using var controller = new PreviewController(registrations, () => new PreviewContext(true, true));
            var before = controller.SummarizeFeatureGates();
            Assert.That(before.TotalRegistrations, Is.EqualTo(4));
            Assert.That(before.DeclaredGateCount, Is.EqualTo(3));
            Assert.That(before.InDevelopmentCount, Is.EqualTo(1));
            Assert.That(before.DisabledByDefaultCount, Is.EqualTo(1));
            Assert.That(before.ClosedInProductionCount, Is.EqualTo(2));
            Assert.That(before.ReleasedCount, Is.EqualTo(1));
            Assert.That(before.LegacyPreviewCount, Is.EqualTo(1));
            Assert.That(before.SessionEnabledGateCount, Is.EqualTo(1)); // Released gate is enabled by default
            Assert.That(before.ClosedInProductionGates.Select(g => g.Id), Is.EquivalentTo(new[] { devId, darkId }));
            Assert.That(before.FormatHeadline(), Does.Contain("默认关闭的新功能：2 项（开发中 1 / 待发布关闭 1）"));
            Assert.That(before.FormatClosedList(), Does.Contain(devId).And.Contain(darkId).And.Not.Contain(relId));

            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.All).Count, Is.EqualTo(4));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.ClosedInProduction).Select(e => e.Definition.Id), Is.EquivalentTo(new[] { devId, darkId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.InDevelopment).Select(e => e.Definition.Id), Is.EquivalentTo(new[] { devId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.DisabledByDefault).Select(e => e.Definition.Id), Is.EquivalentTo(new[] { darkId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.Released).Select(e => e.Definition.Id), Is.EquivalentTo(new[] { relId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.SessionActive).Select(e => e.Definition.Id), Is.EquivalentTo(new[] { relId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.All, "inv-dev").Select(e => e.Definition.Id), Is.EquivalentTo(new[] { devId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.ClosedInProduction, "Development/inv-dev").Select(e => e.Definition.Id), Is.EquivalentTo(new[] { devId }));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.All, "legacy").Select(e => e.Definition.Id), Is.EquivalentTo(new[] { "legacy-preview" }));
            Assert.That(FeatureGateInventory.ShortModeLabel(PreviewMode.Toggle), Is.EqualTo("旧开关"));
            Assert.That(FeatureGateInventory.ShortModeLabel(PreviewMode.Selection), Is.EqualTo("旧候选"));
            Assert.That(FeatureGateInventory.ShortModeLabel(PreviewMode.Information), Is.EqualTo("专用入口"));

            Assert.That(FeatureGateInventory.FormatEntryLabel(registrations[0]), Does.StartWith("[关·开发中] Dev Gate"));
            Assert.That(FeatureGateInventory.FormatEntryLabel(legacyEntry), Is.EqualTo("Legacy Preview"));

            string statusAll = controller.ExecuteAsync("status", "all").GetAwaiter().GetResult();
            Assert.That(statusAll, Does.StartWith("默认关闭的新功能：2 项"));

            string frozenList = before.FormatClosedList();
            controller.ExecuteAsync("on", devId).GetAwaiter().GetResult();
            var afterOn = controller.SummarizeFeatureGates();
            Assert.That(before.WasEnabled(devId), Is.False);
            Assert.That(afterOn.WasEnabled(devId), Is.True);
            Assert.That(before.FormatClosedList(), Is.EqualTo(frozenList));
            Assert.That(afterOn.FormatClosedList(), Is.Not.EqualTo(frozenList));
            Assert.That(afterOn.ClosedInProductionCount, Is.EqualTo(2));
            Assert.That(afterOn.SessionEnabledGateCount, Is.EqualTo(2));
            Assert.That(FeatureGateInventory.FormatEntryLabel(registrations[0]), Does.StartWith("[开·开发中] Dev Gate"));
            Assert.That(FeatureGateInventory.Filter(controller.Entries, FeatureGateFilterMode.SessionActive).Select(e => e.Definition.Id), Is.EquivalentTo(new[] { devId, relId }));
        }

        [Test]
        public void InventoryHandlesLegacyOnlyControllerCleanly()
        {
            var legacy = new PreviewRegistration(
                new PreviewDefinition("legacy-only", "Legacy Only", "其他预览", "rule", "cmd", PreviewMode.Information),
                new DelegatePreviewAdapter(status: () => "info"));
            using var controller = new PreviewController(new[] { legacy }, () => new PreviewContext(true, false));

            var snapshot = controller.SummarizeFeatureGates();
            Assert.That(snapshot.DeclaredGateCount, Is.Zero);
            Assert.That(snapshot.ClosedInProductionCount, Is.Zero);
            Assert.That(snapshot.LegacyPreviewCount, Is.EqualTo(1));
            Assert.That(snapshot.FormatHeadline(), Does.Contain("声明式新功能门控：0 项"));
            Assert.That(snapshot.FormatClosedList(), Does.Contain("没有处于默认关闭状态"));
            Assert.That(controller.ExecuteAsync("status", "all").GetAwaiter().GetResult(), Does.StartWith("[legacy-only]"));
        }
    }
}
