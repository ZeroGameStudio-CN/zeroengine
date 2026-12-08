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
    }
}
